using RecursiveAI.OneWebRuntime.Cssom;

namespace RecursiveAI.OneWebRuntime.Cssom
{
    public partial class CSSStyleRule
    {
        private StylePropertyMap? _styleMap;

        /// <summary>Implements <c>styleMap</c> (CSS Typed OM §3.2): the rule's declarations as a typed map, the same object each time.</summary>
        public virtual partial StylePropertyMap StyleMap => _styleMap ??= new StylePropertyMap(new RuleBacking(this, _block));
    }
}

namespace RecursiveAI.OneWebRuntime.Dom
{
    public partial class Element
    {
        private StylePropertyMapReadOnly? _computedStyleMap;

        /// <summary>
        /// Implements <c>computedStyleMap()</c> (CSS Typed OM §3.1): the element's computed values as a typed map. The same object each time, and
        /// live: it reads the document's current style when asked.
        /// </summary>
        public virtual partial StylePropertyMapReadOnly ComputedStyleMap() =>
            _computedStyleMap ??= new StylePropertyMapReadOnly(new ComputedBacking(Ctx.Styles, this, null, computedOnly: true), computed: true);
    }
}

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class HTMLElement
    {
        private StylePropertyMap? _attributeStyleMap;

        /// <summary>Implements <c>attributeStyleMap</c> (CSS Typed OM §3.2): the <c>style</c> attribute as a typed map, the same object each time. Writes update the attribute.</summary>
        public virtual partial StylePropertyMap AttributeStyleMap => _attributeStyleMap ??= new StylePropertyMap(new InlineBacking(this));
    }
}

namespace RecursiveAI.OneWebRuntime.Svg
{
    public partial class SVGElement
    {
        private StylePropertyMap? _attributeStyleMap;

        /// <summary>Implements <c>attributeStyleMap</c> (CSS Typed OM §3.2): the <c>style</c> attribute as a typed map, the same object each time. Writes update the attribute.</summary>
        public virtual partial StylePropertyMap AttributeStyleMap => _attributeStyleMap ??= new StylePropertyMap(new InlineBacking(this));
    }
}
