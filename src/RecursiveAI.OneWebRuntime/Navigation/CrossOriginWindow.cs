using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Navigation;

/// <summary>
/// What script sees of a window of another origin (HTML §7.2.3 "cross-origin objects"): an object made in the asker's own engine with
/// only the members HTML allows. Nothing of the other document is in that engine, so there is nothing else to reach.
/// </summary>
internal static class CrossOriginWindow
{
    // The factory runs in the asker's realm, where script can replace any global or prototype member. So it takes every built-in it uses into
    // a constant before the realm runs script (see Prepare), and at call time looks nothing up that script can reach: its objects and
    // descriptors have a null prototype or only own properties, and it uses no iterators, regular expressions or methods of them.
    private const string Factory = """
        (function () {
          'use strict';
          const P = Proxy, apply = Reflect.apply, define = Reflect.defineProperty, prototypeOf = Reflect.getPrototypeOf;
          const descriptorOf = Reflect.getOwnPropertyDescriptor, Refusal = DOMException, Mistake = TypeError;
          const toStringTag = Symbol.toStringTag, hasInstance = Symbol.hasInstance, spreadable = Symbol.isConcatSpreadable;
          return function (lookup, names, postMessage, navigate, focus, close) {
            const deny = () => { throw new Refusal('Blocked a frame from accessing a cross-origin frame.', 'SecurityError'); };
            const quiet = k => k === 'then' || k === toStringTag || k === hasInstance || k === spreadable;
            const method = value => ({ __proto__: null, value, writable: false, enumerable: false, configurable: true });
            const accessor = (get, set) => ({ __proto__: null, get, set, enumerable: false, configurable: true });
            const element = value => ({ __proto__: null, value, writable: true, enumerable: true, configurable: true });
            // HTML "CrossOriginGetOwnPropertyHelper": `read` gives the descriptor script gets, or undefined for a name it may not see.
            const restrict = (read, keys) => new P({ __proto__: null }, {
              __proto__: null,
              get(t, k, receiver) {
                const d = read(k);
                if (!d) return quiet(k) ? undefined : deny();
                return 'value' in d ? d.value : d.get ? apply(d.get, receiver, []) : deny();
              },
              set(t, k, v, receiver) {
                const d = read(k);
                if (!d || !d.set) deny();
                apply(d.set, receiver, [v]);
                return true;
              },
              has(t, k) { return !!read(k) || quiet(k) || deny(); },
              getOwnPropertyDescriptor(t, k) {
                return read(k) || (quiet(k) ? { __proto__: null, value: undefined, writable: false, enumerable: false, configurable: true } : deny());
              },
              ownKeys() {
                const list = keys(), all = [];
                let n = 0;
                for (; n < list.length; n++) define(all, n, element(list[n]));
                define(all, n++, element('then'));
                define(all, n++, element(toStringTag));
                define(all, n++, element(hasInstance));
                define(all, n++, element(spreadable));
                return all;
              },
              defineProperty: deny,
              deleteProperty: deny,
              getPrototypeOf() { return null; },
              setPrototypeOf(t, p) { return p === null; },
              preventExtensions() { return false; },
            });
            // An accessor run on an object that only inherits from a cross-origin one is a TypeError. What script holds may be the engine's
            // own proxy over ours, so the test is for the null prototype, not for identity.
            const only = self => { if (prototypeOf(self) !== null) throw new Mistake('Illegal invocation'); };
            const getter = (name, value) => descriptorOf({ get [name]() { only(this); return value(); } }, name).get;
            const setter = (name, run) => descriptorOf({ set [name](v) { only(this); run(v); } }, name).set;

            const operations = { close() { close(); }, focus() { focus(); }, blur() {} };
            const replace = { replace(url) { navigate(`${url}`, true); } }.replace;
            const onLocation = { __proto__: null,
              href: accessor(undefined, setter('href', v => navigate(`${v}`, false))),
              replace: method(replace),
            };
            const location = restrict(k => typeof k === 'string' ? onLocation[k] : undefined, () => ['href', 'replace']);

            let proxy;
            const members = ['window', 'self', 'location', 'close', 'closed', 'focus', 'blur', 'frames', 'length', 'top', 'opener', 'parent', 'postMessage'];
            const own = { __proto__: null };
            own.window = accessor(getter('window', () => proxy));
            own.self = accessor(getter('self', () => proxy));
            own.frames = accessor(getter('frames', () => proxy));
            own.closed = accessor(getter('closed', () => lookup('closed')));
            own.length = accessor(getter('length', () => lookup('length')));
            own.top = accessor(getter('top', () => lookup('top')));
            own.opener = accessor(getter('opener', () => lookup('opener')));
            own.parent = accessor(getter('parent', () => lookup('parent')));
            own.location = accessor(getter('location', () => location), setter('location', v => navigate(`${v}`, false)));
            own.close = method(operations.close);
            own.focus = method(operations.focus);
            own.blur = method(operations.blur);
            own.postMessage = method(postMessage);
            const isIndex = k => {
              for (let i = 0; i < k.length; i++) if (k[i] < '0' || k[i] > '9') return false;
              return k.length > 0;
            };
            // A child window by index or by name.
            const read = k => {
              if (typeof k !== 'string') return undefined;
              if (own[k]) return own[k];
              const value = lookup(k);
              return value === undefined ? undefined : { __proto__: null, value, writable: false, enumerable: isIndex(k), configurable: true };
            };
            proxy = restrict(read, () => {
              const list = names();
              let n = list.length;
              for (let i = 0; i < members.length; i++) define(list, n++, element(members[i]));
              return list;
            });
            return proxy;
          };
        })()
        """;

    internal static JsObject Create(ScriptingContext asker, Navigable target)
    {
        JsRealm js = asker.Realm.Js;
        JsValue Window(Navigable? n) => n is null ? JsValue.Null : JsValue.FromObject(n.WindowProxyFor(asker));
        JsObject lookup = js.NewFunction("lookup", 1, (_, args) =>
        {
            string name = args.Length > 0 ? js.ToDisplayString(args[0]) : string.Empty;
            switch (name)
            {
                case "parent":
                    return Window(target.IsDetached ? null : target.Parent ?? target);
                case "top":
                    return Window(target.IsDetached ? null : target.Top);
                case "opener":
                    return Window(target.IsClosed ? null : target.Opener);
                case "closed":
                    return JsValue.FromBoolean(target.IsClosed);
                case "length":
                    return JsValue.FromNumber(target.Children.Count);
            }

            if (int.TryParse(name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index))
            {
                return index < target.Children.Count ? Window(target.Children[index]) : JsValue.Undefined;
            }

            foreach (Navigable child in target.Children)
            {
                if (name.Length > 0 && child.Name == name)
                {
                    return Window(child);
                }
            }

            return JsValue.Undefined;
        });
        JsObject names = js.NewFunction("names", 0, (_, _) =>
        {
            var indices = new JsValue[target.Children.Count];
            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = JsValue.FromString(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            return JsValue.FromObject(js.NewArray(indices));
        });
        JsObject navigate = js.NewFunction("navigate", 2, (_, args) =>
        {
            // Relative to the document that asked; javascript: URLs are for the same origin only, and this is not.
            ScriptingContext from = asker.Agent.Running(asker);
            UrlRecord? url = UrlParser.Parse(js.ToDisplayString(args[0]), UrlParser.Parse(from.DocumentObject!.BaseUrl, null), from.DocumentObject.UrlEncoding);
            if (url is null)
            {
                throw WebErrors.Dom("Failed to parse the URL.", "SyntaxError");
            }

            if (url.Scheme != "javascript" && Uri.TryCreate(url.Serialize(), UriKind.Absolute, out Uri? uri))
            {
                using IDisposable scope = from.MakeCurrent();
                target.Navigate(target.ActiveContext, new Host.NavigationRequest(uri, args[1].AsBoolean ? Host.NavigationKind.Replace : Host.NavigationKind.Push) { Referrer = from.DocumentUrl });
            }

            return JsValue.Undefined;
        });
        JsObject focus = js.NewFunction("focus", 0, (_, _) => JsValue.Undefined);
        JsObject close = js.NewFunction("close", 0, (_, _) =>
        {
            if (target.MayBeNavigatedBy(asker.Agent.Running(asker)))
            {
                target.CloseFromScript();
            }

            return JsValue.Undefined;
        });
        // The asker's own postMessage, over a wrapper of the other window that script never gets: it converts and clones in the asker's
        // realm. Both stay here: the call is made from the host, so that nothing script can replace sees the wrapper.
        (JsValue factory, JsValue post) = asker.Realm.CrossOriginWindow
            ?? throw new InvalidOperationException("The realm was not prepared for windows of another origin.");
        // A stand-in, not the window itself: the engine keeps a wrapper for as long as its object lives, and the other window may
        // outlive the asker's whole engine.
        JsValue self = JsValue.FromObject(asker.Realm.WrapGlobal(new Html.Window(target.ActiveContext)));
        JsObject postMessage = js.NewFunction("postMessage", 1, (_, args) => js.Call(post, self, args.ToArray()));
        return js.Call(factory, JsValue.Undefined, JsValue.FromObject(lookup), JsValue.FromObject(names), JsValue.FromObject(postMessage), JsValue.FromObject(navigate), JsValue.FromObject(focus), JsValue.FromObject(close)).AsObject!;
    }

    /// <summary>
    /// Takes what <see cref="Create"/> needs from a realm. Call it before the realm runs any script of its document: what script can
    /// replace afterwards is never read again.
    /// </summary>
    internal static void Prepare(WebRealm realm) =>
        realm.CrossOriginWindow = (realm.Js.Evaluate(Factory, "cross-origin-window"), realm.Js.Get(realm.Js.Global, "postMessage"));
}
