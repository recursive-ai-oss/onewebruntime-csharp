using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>
/// Defines the members of a generated interface on the engine's platform-object layer with the error handling every member shares:
/// exceptions from behaviour map to the errors script sees (<see cref="ErrorMap"/>), <c>[CEReactions]</c> members run inside the custom element
/// reactions seam, and promise-returning operations reject instead of throwing.
/// </summary>
internal static class Binder
{
    public static JsObject Operation(WebRealm realm, JsInterface iface, string name, int length, JsPlatformOperation body, JsExtendedAttributes flags = JsExtendedAttributes.None, bool reactions = false, bool promise = false) =>
        iface.Operation(
            name,
            length,
            (self, args) =>
            {
                using var scope = new CallScope(realm, reactions);
                try
                {
                    return body(self, args);
                }
                catch (Exception e) when (e is not JsLimitException && (promise || e is not JsException))
                {
                    if (promise)
                    {
                        return Out.RejectedPromise(realm, e);
                    }
                    throw ErrorMap.Map(realm, e) ?? Rethrow(e);
                }
            },
            promise ? flags | JsExtendedAttributes.ReturnsPromise : flags);

    /// <summary>Whether an object on the prototype chain of <paramref name="self"/> has this property.</summary>
    public static bool PrototypeHas(WebRealm realm, JsObject self, string name) =>
        realm.Js.GetPrototypeOf(self) is { } prototype && realm.Js.Has(prototype, name);

    public static void Attribute(WebRealm realm, JsInterface iface, string name, JsPlatformGetter getter, JsPlatformSetter? setter, JsExtendedAttributes flags = JsExtendedAttributes.None, bool reactions = false, bool promise = false)
    {
        // Touch Events §5.4: the legacy handler attributes should be left out where there is no touch input. Pages read
        // 'ontouchstart' in window to tell a phone from a desktop.
        if (realm.Host.Navigator.MaxTouchPoints == 0 && name.StartsWith("ontouch", StringComparison.Ordinal))
        {
            return;
        }
        iface.Attribute(
            name,
            self =>
            {
                using var scope = new CallScope(realm, false);
                try
                {
                    return getter(self);
                }
                catch (Exception e) when (e is not JsLimitException && (promise || e is not JsException))
                {
                    if (promise)
                    {
                        return Out.RejectedPromise(realm, e);
                    }
                    throw ErrorMap.Map(realm, e) ?? Rethrow(e);
                }
            },
            setter is null ? null : (self, value) =>
            {
                using var scope = new CallScope(realm, reactions);
                try
                {
                    setter(self, value);
                }
                catch (Exception e) when (e is not (JsException or JsLimitException))
                {
                    throw ErrorMap.Map(realm, e) ?? Rethrow(e);
                }
            },
            promise ? flags | JsExtendedAttributes.ReturnsPromise : flags);
    }

    public static JsObject StaticOperation(WebRealm realm, JsInterface iface, string name, int length, HostFunction body, bool reactions = false, bool promise = false) =>
        iface.StaticOperation(
            name,
            length,
            (self, args) =>
            {
                using var scope = new CallScope(realm, reactions);
                try
                {
                    return body(self, args);
                }
                catch (Exception e) when (e is not JsLimitException && (promise || e is not JsException))
                {
                    if (promise)
                    {
                        return Out.RejectedPromise(realm, e);
                    }
                    throw ErrorMap.Map(realm, e) ?? Rethrow(e);
                }
            });

    public static JsObject NamespaceOperation(WebRealm realm, JsNamespace ns, string name, int length, HostFunction body, bool promise = false) =>
        ns.Operation(
            name,
            length,
            (self, args) =>
            {
                using var scope = new CallScope(realm, false);
                try
                {
                    return body(self, args);
                }
                catch (Exception e) when (e is not JsLimitException && (promise || e is not JsException))
                {
                    if (promise)
                    {
                        return Out.RejectedPromise(realm, e);
                    }
                    throw ErrorMap.Map(realm, e) ?? Rethrow(e);
                }
            });

    // An exception the engine's own mapping handles (it keeps the .NET type and stack): rethrown as it is.
    private static Exception Rethrow(Exception e)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e).Throw();
        return e;
    }

    /// <summary>Runs host code called from a script trap (an observable array's) inside the member-call seams, with the usual exception mapping.</summary>
    public static T Guard<T>(WebRealm realm, Func<T> body)
    {
        using var scope = new CallScope(realm, false);
        try
        {
            return body();
        }
        catch (Exception e) when (e is not (JsException or JsLimitException))
        {
            throw ErrorMap.Map(realm, e) ?? Rethrow(e);
        }
    }

    /// <summary>The seams around one member call: the custom element reactions scope and the host's ambient scope.</summary>
    private readonly struct CallScope : IDisposable
    {
        private readonly ICustomElementReactions? _reactions;
        private readonly IDisposable? _ambient;
        private readonly WebRealm _realm;

        public CallScope(WebRealm realm, bool reactions)
        {
            _realm = realm;
            _reactions = reactions ? realm.Reactions : null;
            _reactions?.Enter();
            _ambient = realm.EnterCall?.Invoke(realm);
            realm.HostCallDepth++;
        }

        public void Dispose()
        {
            _realm.HostCallDepth--;
            _ambient?.Dispose();
            _reactions?.Leave();
        }
    }

    /// <summary>The generated steps of one interface constructor: converts the arguments and makes the object.</summary>
    public delegate JsValue ConstructBody(WebRealm realm, JsInterface iface, ReadOnlySpan<JsValue> args, JsObject newTarget);

    /// <summary>
    /// Runs the constructor steps of an interface (Web IDL 3.7.1) inside the host's ambient scope, so a platform constructor such as <c>new Text()</c>
    /// or <c>new Range()</c> finds the document that is running, with the same exception mapping as every other member.
    /// </summary>
    public static JsValue Construct(WebRealm realm, JsInterface iface, ReadOnlySpan<JsValue> args, JsObject newTarget, ConstructBody body)
    {
        using var scope = new CallScope(realm, false);
        try
        {
            JsValue made = body(realm, iface, args, newTarget);
            realm.KeepConstructed(made);
            return made;
        }
        catch (Exception e) when (e is not (JsException or JsLimitException))
        {
            throw ErrorMap.Map(realm, e) ?? Rethrow(e);
        }
    }

    /// <summary>Runs a constructor body with the same exception mapping.</summary>
    public static JsValue Construct(WebRealm realm, Func<JsValue> body)
    {
        using var scope = new CallScope(realm, false);
        try
        {
            JsValue made = body();
            realm.KeepConstructed(made);
            return made;
        }
        catch (Exception e) when (e is not (JsException or JsLimitException))
        {
            throw ErrorMap.Map(realm, e) ?? Rethrow(e);
        }
    }

    /// <summary>
    /// The constructor of an <c>[HTMLConstructor]</c> interface (HTML 3.2.3): throws <c>Illegal constructor</c> when called as the interface itself, else asks
    /// the realm's seam for the element of <paramref name="newTarget"/>'s definition and returns its wrapper with the prototype of <paramref name="newTarget"/>.
    /// </summary>
    public static JsValue HtmlConstructor(WebRealm realm, JsInterface iface, JsObject newTarget)
    {
        if (iface.IsActiveFunction(newTarget) || realm.HtmlConstructor is null)
        {
            throw JsPlatform.IllegalConstructor(iface.Name, false);
        }
        using var scope = new CallScope(realm, false);
        try
        {
            var element = realm.HtmlConstructor(realm, iface, newTarget);
            if (realm.TryGetWrapper(element, out var existing))
            {
                // An element being upgraded keeps its wrapper; it only takes the prototype of new.target.
                realm.Js.SetPrototypeOf(existing, iface.PrototypeFor(newTarget));
                return JsValue.FromObject(existing);
            }
            var made = iface.NewObject(element, newTarget);
            realm.Keep(element, made);
            return JsValue.FromObject(made);
        }
        catch (Exception e) when (e is not (JsException or JsLimitException))
        {
            throw ErrorMap.Map(realm, e) ?? Rethrow(e);
        }
    }

    /// <summary>The TypeError for a call with too few arguments.</summary>
    public static JsException TooFew(string member, string signature, int required, int found) =>
        JsPlatform.ArgumentsRequired(member, signature, required, found);
}
