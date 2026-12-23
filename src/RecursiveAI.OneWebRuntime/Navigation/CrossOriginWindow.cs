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
    // Each realm's factory, compiled once.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WebRealm, JsObject> s_factories = [];

    private const string Factory = """
        (function (lookup, names, post, self, navigate, focus, close) {
          'use strict';
          const deny = () => { throw new DOMException('Blocked a frame from accessing a cross-origin frame.', 'SecurityError'); };
          const quiet = k => k === 'then' || k === Symbol.toStringTag || k === Symbol.hasInstance || k === Symbol.isConcatSpreadable;
          // HTML "CrossOriginGetOwnPropertyHelper": `read` gives the descriptor script gets, or undefined for a name it may not see.
          const restrict = (target, read, keys) => new Proxy(target, {
            get(t, k, receiver) {
              const d = read(k);
              if (!d) return quiet(k) ? undefined : deny();
              return 'value' in d ? d.value : d.get ? Reflect.apply(d.get, receiver, []) : deny();
            },
            set(t, k, v, receiver) {
              const d = read(k);
              if (!d || !d.set) deny();
              Reflect.apply(d.set, receiver, [v]);
              return true;
            },
            has(t, k) { return !!read(k) || quiet(k) || deny(); },
            getOwnPropertyDescriptor(t, k) {
              return read(k) || (quiet(k) ? { value: undefined, writable: false, enumerable: false, configurable: true } : deny());
            },
            ownKeys() { return [...keys(), 'then', Symbol.toStringTag, Symbol.hasInstance, Symbol.isConcatSpreadable]; },
            defineProperty: deny,
            deleteProperty: deny,
            getPrototypeOf() { return null; },
            setPrototypeOf(t, p) { return p === null; },
            preventExtensions() { return false; },
          });
          const method = value => ({ value, writable: false, enumerable: false, configurable: true });
          const accessor = (get, set) => ({ get, set, enumerable: false, configurable: true });
          // An accessor run on an object that only inherits from a cross-origin one is a TypeError. What script holds may be the engine's
          // own proxy over ours, so the test is for the null prototype, not for identity.
          const only = self => { if (Object.getPrototypeOf(self) !== null) throw new TypeError('Illegal invocation'); };
          const getter = (name, value) => Object.getOwnPropertyDescriptor({ get [name]() { only(this); return value(); } }, name).get;
          const setter = (name, run) => Object.getOwnPropertyDescriptor({ set [name](v) { only(this); run(v); } }, name).set;

          const operations = {
            close() { close(); }, focus() { focus(); }, blur() {},
            postMessage(message) { return post.apply(self, arguments); },
          };
          const replace = { replace(url) { navigate(`${url}`, true); } }.replace;
          const onLocation = { __proto__: null,
            href: accessor(undefined, setter('href', v => navigate(`${v}`, false))),
            replace: method(replace),
          };
          const location = restrict({ __proto__: null }, k => typeof k === 'string' ? onLocation[k] : undefined, () => ['href', 'replace']);

          let proxy;
          const members = ['window', 'self', 'location', 'close', 'closed', 'focus', 'blur', 'frames', 'length', 'top', 'opener', 'parent', 'postMessage'];
          const own = { __proto__: null };
          for (const name of ['window', 'self', 'frames']) own[name] = accessor(getter(name, () => proxy));
          for (const name of ['closed', 'length', 'top', 'opener', 'parent']) own[name] = accessor(getter(name, () => lookup(name)));
          own.location = accessor(getter('location', () => location), setter('location', v => navigate(`${v}`, false)));
          for (const name of ['close', 'focus', 'blur', 'postMessage']) own[name] = method(operations[name]);
          // A child window by index or by name.
          const read = k => {
            if (typeof k !== 'string') return undefined;
            if (own[k]) return own[k];
            const value = lookup(k);
            return value === undefined ? undefined : { value, writable: false, enumerable: /^\d+$/.test(k), configurable: true };
          };
          proxy = restrict({ __proto__: null }, read, () => [...names(), ...members]);
          return proxy;
        })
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
        // The asker's own postMessage over a wrapper of the other window that script never gets: it converts and clones in the asker's realm.
        JsValue post = js.Get(js.Global, "postMessage");
        // A stand-in, not the window itself: the engine keeps a wrapper for as long as its object lives, and the other window may
        // outlive the asker's whole engine.
        JsObject self = asker.Realm.WrapGlobal(new Html.Window(target.ActiveContext));
        JsValue factory = JsValue.FromObject(FactoryOf(asker.Realm));
        return js.Call(factory, JsValue.Undefined, JsValue.FromObject(lookup), JsValue.FromObject(names), post, JsValue.FromObject(self), JsValue.FromObject(navigate), JsValue.FromObject(focus), JsValue.FromObject(close)).AsObject!;
    }

    /// <summary>Compiles the factory of a realm that is about to take no more source.</summary>
    internal static void Prepare(WebRealm realm) => FactoryOf(realm);

    private static JsObject FactoryOf(WebRealm realm) => s_factories.GetValue(realm, r => r.Js.Evaluate(Factory, "cross-origin-window").AsObject!);
}
