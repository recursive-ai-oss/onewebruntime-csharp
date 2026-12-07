using System;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// The origin comparisons the access rules of HTML §7.2 build on, in one place: "same origin" (§7.1.1) between two documents, and the
/// cross-origin <c>Location</c> access rules (§7.2.4.? "CrossOriginProperties" and "CrossOriginGetOwnPropertyHelper") that decide what script
/// of one origin may do with the <c>Location</c> of another.
/// </summary>
/// <remarks>
/// One top-level navigable cannot reach a document of another origin yet; the rules matter as soon as a window can hold a reference to a
/// <c>Location</c> that is not its own (iframes, <c>window.open</c>), and <see cref="Html.Location"/> already asks them on every member.
/// </remarks>
internal static class OriginAccess
{
    /// <summary>
    /// HTML §7.1.1 "same origin": two tuple origins are the same when scheme, host and port are; an opaque origin is the same only as itself, so
    /// two documents from <c>data:</c> URLs are never the same origin, but an <c>about:blank</c> document that inherited its creator's origin is.
    /// </summary>
    internal static bool SameOrigin(ScriptingContext a, ScriptingContext b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return ReferenceEquals(a, b) || string.Equals(a.StorageKey, b.StorageKey, StringComparison.Ordinal);
    }

    /// <summary>
    /// The properties a cross-origin <c>Location</c> exposes (HTML §7.2.4.? CrossOriginProperties): the setter of <c>href</c> and the method
    /// <c>replace</c>. Everything else, including reading <c>href</c>, is blocked.
    /// </summary>
    internal static bool IsCrossOriginLocationMember(string member, bool write) =>
        member == "replace" || (member == "href" && write);

    /// <summary>
    /// Throws the <c>SecurityError</c> that script of another origin gets for a <c>Location</c> member the cross-origin rules do not expose.
    /// </summary>
    /// <param name="target">The environment that owns the <c>Location</c>.</param>
    /// <param name="member">The IDL member name.</param>
    /// <param name="write">True for an attribute setter or a method call.</param>
    /// <exception cref="Dom.DomException"><c>SecurityError</c> when the incumbent environment is another origin and the member is not exposed.</exception>
    internal static void CheckLocationAccess(ScriptingContext target, string member, bool write)
    {
        ScriptingContext? incumbent = ScriptingContext.Current;
        if (incumbent is null || SameOrigin(incumbent, target) || IsCrossOriginLocationMember(member, write))
        {
            return;
        }

        throw WebErrors.Dom("Blocked a frame with origin \"" + incumbent.OriginString + "\" from accessing a cross-origin frame (Location." + member + ").", "SecurityError");
    }
}
