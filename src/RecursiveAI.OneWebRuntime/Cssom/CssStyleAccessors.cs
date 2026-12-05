using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Bindings;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>
/// The property attributes of <c>CSSStyleProperties</c> in script (CSSOM §6.7.1): <c>el.style.backgroundColor</c>, <c>el.style.webkitMask</c> and
/// <c>el.style["background-color"]</c>, for style declarations and computed style alike. They are not in the Web IDL, so the table of
/// <see cref="CssPropertyNames"/> drives them. A realm defines them on its <c>CSSStyleProperties.prototype</c> the first time it wraps a
/// style declaration, not when the interface installs, so a page that never reads a style costs nothing.
/// </summary>
internal static class CssStyleAccessors
{
    /// <summary>Defines one accessor per property attribute on the prototype of the realm's <c>CSSStyleProperties</c>.</summary>
    internal static void Define(WebRealm realm)
    {
        JsInterface iface = realm.InterfaceOf(CSSStylePropertiesJs.Binding)!;
        foreach (CssPropertyName entry in CssPropertyNames.All)
        {
            string attribute = entry.Name;
            string member = "CSSStyleProperties." + attribute;
            // CSSOM §6.7.1: the getter is getPropertyValue(property); the setter, [CEReactions] and [LegacyNullToEmptyString], is setProperty(property, value, "").
            Binder.Attribute(
                realm,
                iface,
                attribute,
                self =>
                {
                    var target = (CSSStyleProperties)self.Target;
                    return JsValue.FromString(target.TryGetPropertyAttribute(attribute, out string value) ? value : string.Empty);
                },
                (self, value) =>
                {
                    var target = (CSSStyleProperties)self.Target;
                    var arg = new Arg(realm, member, attribute + " { set; }", "value");
                    target.TrySetPropertyAttribute(attribute, Conv.NullToEmptyString(arg, value));
                },
                JsExtendedAttributes.None,
                reactions: true);
        }
    }
}
