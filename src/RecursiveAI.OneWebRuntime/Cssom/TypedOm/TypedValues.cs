using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneWebRuntime.Geometry;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>
/// The text side of CSS Typed OM: turning declaration text into typed values (§5 reification, <c>CSSStyleValue.parse</c>) and
/// typed values into text (§5.2 "create an internal representation"). Declaration text is the serialization the CSSOM keeps,
/// so the typed model is a second view of the same declarations rather than a second store.
/// </summary>
internal static class TypedValues
{
    private const int MaxMathDepth = 64;

    // The walks over unparsed values keep their own stacks, so they take the whole tree: the parser otherwise stops matching brackets
    // at a depth that browsers go well past. Its limits on input length and token count still apply.
    private static readonly CssParseOptions s_anyDepth = new() { MaxNestingDepth = int.MaxValue };

    // ---------------------------------------------------------------- property names

    /// <summary>The name a map looks a property up under: lower case unless it is a custom property name (§3).</summary>
    public static string NormalizeName(string property) =>
        IsCustomName(property) ? property : CssStrings.AsciiLower(property);

    public static bool IsCustomName(string property) => property.StartsWith("--", StringComparison.Ordinal);

    /// <summary>§3 "valid CSS property": a custom property name or a property the style engine knows (aliases and shorthands included).</summary>
    public static bool IsValidProperty(string name) =>
        IsCustomName(name) || (PropertyTable.TryGet(name, out PropertyInfo? info) && info is not null);

    public static PropertyInfo? Info(string name) => PropertyTable.TryGet(name, out PropertyInfo? info) ? info : null;

    /// <summary>List-valued properties take comma-separated iterations (§3); <c>filter</c> and its relatives take space-separated ones.</summary>
    public static bool IsCommaList(string name) => Info(name) is { Syntax: { } syntax } && syntax.Contains('#');

    public static bool IsSpaceList(string name) => name is "filter" or "backdrop-filter";

    public static bool IsListValued(string name) => !IsCustomName(name) && (IsCommaList(name) || IsSpaceList(name));

    public static bool IsShorthand(string name) => Info(name) is { IsShorthand: true };

    // ---------------------------------------------------------------- numeric parsing

    /// <summary>Parses one numeric component value (§4.3.1 <c>parse</c>); null when it is not a number, percentage, known dimension or supported math function.</summary>
    public static CSSNumericValue? ParseNumeric(string cssText)
    {
        List<ComponentValue> parts = Components(CssTree.ParseComponentValueList(cssText).Values);
        return parts.Count == 1 ? NumericOf(parts[0], false) : null;
    }

    /// <summary>The non-blank top-level component values of a list.</summary>
    public static List<ComponentValue> Components(ComponentValueList list)
    {
        var parts = new List<ComponentValue>();
        foreach (ComponentValue cv in list)
        {
            if (!cv.IsWhitespace)
            {
                parts.Add(cv);
            }
        }

        return parts;
    }

    /// <summary>§5.6 "reify a numeric value": a unit value for a number, percentage or dimension, a math value for calc(), min(), max() and clamp(); null otherwise.</summary>
    /// <param name="cv">The component value.</param>
    /// <param name="canonical">True for computed values: units become the canonical unit of their type.</param>
    public static CSSNumericValue? NumericOf(ComponentValue cv, bool canonical)
    {
        CSSNumericValue? v = NumericCore(cv);
        if (v is null || !canonical)
        {
            return v;
        }

        // A computed calc() whose terms fold to one unit is that unit value (CSS Values 4 §10.9).
        v = Canonical(v);
        return v is CSSMathSum { Items: [CSSUnitValue only] } ? only : v;
    }

    private static CSSNumericValue? NumericCore(ComponentValue cv)
    {
        switch (cv.Kind)
        {
            case ComponentValueKind.Token:
                CssToken t = cv.Token;
                switch (t.Kind)
                {
                    case CssTokenKind.Number:
                        return new CSSUnitValue(t.NumberValue, "number");
                    case CssTokenKind.Percentage:
                        return new CSSUnitValue(t.NumberValue, "percent");
                    case CssTokenKind.Dimension:
                        string? unit = TypedUnits.Canonicalize(t.Value);
                        return unit is null || unit is "number" or "percent" ? null : new CSSUnitValue(t.NumberValue, unit);
                    default:
                        return null;
                }

            case ComponentValueKind.Function:
                try
                {
                    return MathOf(cv, 0);
                }
                catch (ArgumentException)
                {
                    return null;
                }
                catch (InvalidOperationException)
                {
                    return null;
                }

            default:
                return null;
        }
    }

    private static CSSNumericValue Canonical(CSSNumericValue v)
    {
        switch (v)
        {
            case CSSUnitValue u:
                if (TypedUnits.TryGet(u.Unit, out TypedUnits.UnitInfo info) && info.Canonical != u.Unit)
                {
                    return new CSSUnitValue(u.Value * info.Ratio, info.Canonical);
                }

                return u;
            case CSSMathSum s:
                return new CSSMathSum(s.Items.ConvertAll(x => (Union<double, CSSNumericValue>)Canonical(x)));
            case CSSMathProduct p:
                return new CSSMathProduct(p.Items.ConvertAll(x => (Union<double, CSSNumericValue>)Canonical(x)));
            case CSSMathNegate n:
                return new CSSMathNegate(Canonical(n.Value));
            case CSSMathInvert i:
                return new CSSMathInvert(Canonical(i.Value));
            case CSSMathMin m:
                return new CSSMathMin(((IReadOnlyList<CSSNumericValue>)m.MathItems).Select(x => (Union<double, CSSNumericValue>)Canonical(x)));
            case CSSMathMax m:
                return new CSSMathMax(((IReadOnlyList<CSSNumericValue>)m.MathItems).Select(x => (Union<double, CSSNumericValue>)Canonical(x)));
            case CSSMathClamp c:
                return new CSSMathClamp(Canonical(c.Lower), Canonical(c.Value), Canonical(c.Upper));
            default:
                return v;
        }
    }

    private static List<Union<double, CSSNumericValue>> Select(this IReadOnlyList<CSSNumericValue> list, Func<CSSNumericValue, Union<double, CSSNumericValue>> f)
    {
        var result = new List<Union<double, CSSNumericValue>>(list.Count);
        foreach (CSSNumericValue v in list)
        {
            result.Add(f(v));
        }

        return result;
    }

    /// <summary>§5.6 "reify a math expression" for calc(), min(), max() and clamp(); null for other functions.</summary>
    private static CSSNumericValue? MathOf(ComponentValue fn, int depth)
    {
        if (depth > MaxMathDepth)
        {
            return null;
        }

        string name = fn.Token.Value.ToLowerInvariant();
        switch (name)
        {
            case "calc":
                {
                    List<ComponentValue> args = Components(fn.Children);
                    int i = 0;
                    CSSNumericValue? sum = ParseSum(args, ref i, true, depth + 1);
                    return sum is not null && i == args.Count ? sum : null;
                }

            case "min":
            case "max":
            case "clamp":
                {
                    var items = new List<Union<double, CSSNumericValue>>();
                    foreach (List<ComponentValue> arg in SplitCommas(fn.Children))
                    {
                        int i = 0;
                        CSSNumericValue? v = ParseSum(arg, ref i, false, depth + 1);
                        if (v is null || i != arg.Count)
                        {
                            return null;
                        }

                        items.Add(v);
                    }

                    if (name == "clamp")
                    {
                        return items.Count == 3 ? new CSSMathClamp(items[0], items[1], items[2]) : null;
                    }

                    if (items.Count == 0)
                    {
                        return null;
                    }

                    return name == "min" ? new CSSMathMin(items) : new CSSMathMax(items);
                }

            default:
                return null;
        }
    }

    private static List<List<ComponentValue>> SplitCommas(ComponentValueList list)
    {
        var groups = new List<List<ComponentValue>>();
        var current = new List<ComponentValue>();
        foreach (ComponentValue cv in list)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (cv.Kind == ComponentValueKind.Token && cv.Token.Kind == CssTokenKind.Comma)
            {
                groups.Add(current);
                current = [];
            }
            else
            {
                current.Add(cv);
            }
        }

        groups.Add(current);
        return groups;
    }

    // calc-sum = product (("+" | "-") product)*; the CSS Values 4 grammar with subtraction as negated addition and division as inverted multiplication (§5.6).
    private static CSSNumericValue? ParseSum(List<ComponentValue> t, ref int i, bool wrapSingle, int depth)
    {
        if (depth > MaxMathDepth)
        {
            return null;
        }

        var items = new List<CSSNumericValue>();
        CSSNumericValue? first = ParseProduct(t, ref i, depth);
        if (first is null)
        {
            return null;
        }

        items.Add(first);
        while (i < t.Count && IsDelim(t[i], '+', '-', out char op))
        {
            i++;
            CSSNumericValue? next = ParseProduct(t, ref i, depth);
            if (next is null)
            {
                return null;
            }

            items.Add(op == '-' ? new CSSMathNegate(next) : next);
        }

        // Nested sums flatten; plain unit values with compatible units merge (CSS Values 4 §10.9 simplification).
        var flat = new List<CSSNumericValue>();
        foreach (CSSNumericValue item in items)
        {
            if (item is CSSMathSum inner)
            {
                flat.AddRange(inner.Items);
            }
            else
            {
                flat.Add(item);
            }
        }

        var merged = new List<CSSNumericValue>();
        foreach (CSSNumericValue item in flat)
        {
            if (item is CSSUnitValue u && merged.FindIndex(m => m is CSSUnitValue mu && TypedUnits.Compatible(mu.Unit, u.Unit)) is { } at and >= 0)
            {
                var existing = (CSSUnitValue)merged[at];
                merged[at] = existing.Unit == u.Unit
                    ? new CSSUnitValue(existing.Value + u.Value, u.Unit)
                    : Merge(existing, u);
            }
            else
            {
                merged.Add(item);
            }
        }

        if (merged.Count == 1 && !wrapSingle)
        {
            return merged[0];
        }

        return new CSSMathSum(merged.ConvertAll(x => (Union<double, CSSNumericValue>)x));
    }

    private static CSSUnitValue Merge(CSSUnitValue a, CSSUnitValue b)
    {
        TypedUnits.TryGet(a.Unit, out TypedUnits.UnitInfo ia);
        return new CSSUnitValue((a.Value * ia.Ratio) + (b.Value * TypedUnits.Ratio(b.Unit, ia.Canonical)), ia.Canonical);
    }

    private static bool IsDelim(ComponentValue cv, char a, char b, out char which)
    {
        which = '\0';
        if (cv.Kind == ComponentValueKind.Token && cv.Token.Kind == CssTokenKind.Delim)
        {
            string v = cv.Token.Value;
            if (v.Length == 1 && (v[0] == a || v[0] == b))
            {
                which = v[0];
                return true;
            }
        }

        return false;
    }

    private static CSSNumericValue? ParseProduct(List<ComponentValue> t, ref int i, int depth)
    {
        CSSNumericValue? acc = ParseFactor(t, ref i, depth);
        while (acc is not null && i < t.Count && IsDelim(t[i], '*', '/', out char op))
        {
            i++;
            CSSNumericValue? next = ParseFactor(t, ref i, depth);
            if (next is null)
            {
                return null;
            }

            acc = acc.Mul(op == '/' ? next.Inverted() : next);
        }

        return acc;
    }

    private static CSSNumericValue? ParseFactor(List<ComponentValue> t, ref int i, int depth)
    {
        if (i >= t.Count)
        {
            return null;
        }

        ComponentValue cv = t[i++];
        switch (cv.Kind)
        {
            case ComponentValueKind.SimpleBlock:
                if (cv.Token.Kind != CssTokenKind.LeftParen)
                {
                    return null;
                }

                List<ComponentValue> inner = Components(cv.Children);
                int j = 0;
                CSSNumericValue? v = ParseSum(inner, ref j, false, depth + 1);
                return v is not null && j == inner.Count ? v : null;
            case ComponentValueKind.Function:
                if (cv.Token.ValueEqualsIgnoreCase("calc"))
                {
                    List<ComponentValue> args = Components(cv.Children);
                    int k = 0;
                    CSSNumericValue? s = ParseSum(args, ref k, false, depth + 1);
                    return s is not null && k == args.Count ? s : null;
                }

                return MathOf(cv, depth + 1);
            default:
                return NumericCore(cv);
        }
    }

    // ---------------------------------------------------------------- unparsed values

    /// <summary>§5.3 "reify a list of component values": the text with each <c>var()</c> pulled out as a <see cref="CSSVariableReferenceValue"/>.</summary>
    public static CSSUnparsedValue Unparsed(string text)
    {
        // Blocks and fallbacks nest as deeply as the text says, so the walk keeps its own stack. A fallback is read from the tree already
        // parsed, not parsed again, which keeps memory in step with the input.
        var result = new Fragments();
        var all = new List<Fragments> { result };
        var work = new Stack<UnparsedStep>();
        var scratch = new List<ComponentValue>();
        foreach (ComponentValue cv in CssTree.ParseComponentValueList(text, s_anyDepth).Values)
        {
            scratch.Add(cv);
        }

        PushReversed(work, scratch, result);
        while (work.TryPop(out UnparsedStep step))
        {
            Fragments to = step.To;
            if (step.Closer != '\0')
            {
                to.Text.Append(step.Closer);
                continue;
            }

            ComponentValue cv = step.Value;
            if (cv.Kind is not (ComponentValueKind.Function or ComponentValueKind.SimpleBlock))
            {
                to.Text.Append(cv.Raw);
                continue;
            }

            scratch.Clear();
            if (cv.Kind == ComponentValueKind.Function && cv.Token.ValueEqualsIgnoreCase("var"))
            {
                to.Flush();
                (string name, Fragments? fallback) = VariableReference(cv, scratch);
                to.Value.AddInternal(new CSSVariableReferenceValue(name, fallback?.Value));
                if (fallback is not null)
                {
                    all.Add(fallback);
                    PushReversed(work, scratch, fallback);
                }

                continue;
            }

            to.Text.Append(cv.Token.Raw);
            if (cv.IsClosed)
            {
                char closer = cv.Kind == ComponentValueKind.Function ? ')' : cv.Token.Kind switch { CssTokenKind.LeftBracket => ']', CssTokenKind.LeftBrace => '}', _ => ')' };
                work.Push(new UnparsedStep(to, default!, closer));
            }

            foreach (ComponentValue child in cv.Children)
            {
                scratch.Add(child);
            }

            PushReversed(work, scratch, to);
        }

        foreach (Fragments fragments in all)
        {
            fragments.Flush();
        }

        return result.Value;
    }

    private static void PushReversed(Stack<UnparsedStep> work, List<ComponentValue> values, Fragments to)
    {
        for (int i = values.Count - 1; i >= 0; i--)
        {
            work.Push(new UnparsedStep(to, values[i], '\0'));
        }
    }

    /// <summary>An unparsed value being built, with the text not yet added to it.</summary>
    private sealed class Fragments
    {
        public CSSUnparsedValue Value { get; } = new(new List<Union<string, CSSVariableReferenceValue>>());

        public StringBuilder Text { get; } = new();

        public void Flush()
        {
            if (Text.Length > 0)
            {
                Value.AddInternal(Text.ToString());
                Text.Clear();
            }
        }
    }

    /// <summary>One thing left to write: a component value, or the closing bracket of a block already opened.</summary>
    private readonly record struct UnparsedStep(Fragments To, ComponentValue Value, char Closer);

    // §5.4 "reify a var() reference": the name, then the fallback as everything after the first comma, collected into fallbackValues.
    private static (string Name, Fragments? Fallback) VariableReference(ComponentValue fn, List<ComponentValue> fallbackValues)
    {
        string name = string.Empty;
        Fragments? fallback = null;
        foreach (ComponentValue cv in fn.Children)
        {
            if (fallback is not null)
            {
                fallbackValues.Add(cv);
                continue;
            }

            if (cv.IsWhitespace)
            {
                continue;
            }

            if (name.Length == 0 && cv.Kind == ComponentValueKind.Token && cv.Token.Kind == CssTokenKind.Ident)
            {
                name = cv.Token.Value;
                continue;
            }

            if (cv.Kind == ComponentValueKind.Token && cv.Token.Kind == CssTokenKind.Comma)
            {
                fallback = new Fragments();
            }
        }

        if (!name.StartsWith("--", StringComparison.Ordinal))
        {
            name = "--" + name.TrimStart('-');
        }

        return (name, fallback);
    }

    /// <summary>True when the text has a <c>var()</c> call anywhere outside strings.</summary>
    public static bool HasVar(string text)
    {
        if (text.IndexOf("var(", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return false;
        }

        return HasVar(CssTree.ParseComponentValueList(text, s_anyDepth).Values);
    }

    private static bool HasVar(ComponentValueList list)
    {
        var work = new Stack<ComponentValueList>();
        work.Push(list);
        while (work.TryPop(out ComponentValueList next))
        {
            foreach (ComponentValue cv in next)
            {
                if (cv.Kind == ComponentValueKind.Function && cv.Token.ValueEqualsIgnoreCase("var"))
                {
                    return true;
                }

                if (cv.Kind != ComponentValueKind.Token)
                {
                    work.Push(cv.Children);
                }
            }
        }

        return false;
    }

    // ---------------------------------------------------------------- reification

    private static readonly HashSet<string> s_cssWide = new(StringComparer.OrdinalIgnoreCase) { "initial", "inherit", "unset", "revert", "revert-layer" };

    public static bool IsCssWide(string text) => s_cssWide.Contains(text.Trim());

    /// <summary>
    /// §5 reification of a declared or computed value: the typed values of each iteration of <paramref name="text"/>.
    /// A value the typed model has no class for becomes a plain <see cref="CSSStyleValue"/> keeping its text.
    /// </summary>
    /// <param name="name">The lower-cased property name.</param>
    /// <param name="text">The serialized value.</param>
    /// <param name="computed">True for computed values, whose numeric units are canonical.</param>
    public static List<CSSStyleValue> Reify(string name, string text, bool computed)
    {
        text = text.Trim();
        var result = new List<CSSStyleValue>();
        if (IsCustomName(name))
        {
            result.Add(Unparsed(text));
            return result;
        }

        if (IsCssWide(text))
        {
            result.Add(new CSSKeywordValue(text.ToLowerInvariant()));
        }
        else if (HasVar(text))
        {
            result.Add(Unparsed(text));
        }
        else if (IsShorthand(name))
        {
            result.Add(new CSSStyleValue(text));
        }
        else if (IsCommaList(name))
        {
            foreach (List<ComponentValue> item in SplitCommas(CssTree.ParseComponentValueList(text).Values))
            {
                result.Add(ReifyItem(name, item, computed));
            }
        }
        else if (IsSpaceList(name) && text != "none")
        {
            // A space-separated list reifies as one iteration per function (filter: blur(1px) grayscale(1)).
            result.Add(new CSSStyleValue(text));
        }
        else
        {
            result.Add(ReifyItem(name, Components(CssTree.ParseComponentValueList(text).Values), computed));
        }

        foreach (CSSStyleValue v in result)
        {
            v.AssociatedProperty = name;
        }

        return result;
    }

    private static CSSStyleValue ReifyItem(string name, List<ComponentValue> parts, bool computed)
    {
        string itemText = JoinRaw(parts);
        if (parts.Count != 1)
        {
            return name == "transform" && TransformOf(parts) is { } tv ? tv : new CSSStyleValue(itemText);
        }

        ComponentValue cv = parts[0];
        PropertyInfo? info = Info(name);
        string syntax = info?.Syntax ?? string.Empty;
        if (cv.Kind == ComponentValueKind.Token)
        {
            CssToken t = cv.Token;
            if (t.Kind == CssTokenKind.Ident)
            {
                string ident = t.Value;
                // CSS Color values have no typed class in level 1 (§5.1): a colour keyword stays a plain CSSStyleValue; currentcolor is an identifier.
                if (syntax.Contains("<color", StringComparison.Ordinal) && !ident.Equals("currentcolor", StringComparison.OrdinalIgnoreCase) && IsColorKeyword(ident))
                {
                    return new CSSStyleValue(itemText);
                }

                return new CSSKeywordValue(ident);
            }

            if (t.Kind is CssTokenKind.Number or CssTokenKind.Percentage or CssTokenKind.Dimension)
            {
                CSSNumericValue? n = NumericOf(cv, computed);
                if (n is not null && AcceptsNumeric(name, syntax))
                {
                    return computed ? ClampComputed(name, n, syntax) : n;
                }

                return new CSSStyleValue(itemText);
            }

            if (t.Kind == CssTokenKind.Url && IsImageProperty(syntax))
            {
                return new CSSImageValue(itemText);
            }

            return new CSSStyleValue(itemText);
        }

        if (cv.Kind == ComponentValueKind.Function)
        {
            if (cv.Token.ValueEqualsIgnoreCase("calc") || cv.Token.ValueEqualsIgnoreCase("min") || cv.Token.ValueEqualsIgnoreCase("max") || cv.Token.ValueEqualsIgnoreCase("clamp"))
            {
                CSSNumericValue? n = NumericOf(cv, computed);
                if (n is not null && AcceptsNumeric(name, syntax))
                {
                    return computed ? ClampComputed(name, n, syntax) : n;
                }

                return new CSSStyleValue(itemText);
            }

            if (name == "transform" && TransformOf(parts) is { } tv)
            {
                return tv;
            }

            if (IsImageProperty(syntax) && IsImageFunction(cv.Token.Value))
            {
                return new CSSImageValue(itemText);
            }
        }

        return new CSSStyleValue(itemText);
    }

    private static string JoinRaw(List<ComponentValue> parts)
    {
        if (parts.Count == 0)
        {
            return string.Empty;
        }

        if (parts.Count == 1)
        {
            return parts[0].Raw.ToString();
        }

        var sb = new StringBuilder();
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(parts[i].Raw);
        }

        return sb.ToString();
    }

    private static bool IsColorKeyword(string ident) =>
        ident.Equals("transparent", StringComparison.OrdinalIgnoreCase) || CssColor.TryParse(ident, out _);

    private static bool IsImageProperty(string syntax) =>
        syntax.Contains("<image", StringComparison.Ordinal) || syntax.Contains("<url", StringComparison.Ordinal) || syntax.Contains("<bg-image", StringComparison.Ordinal)
        || syntax.Contains("<mask-reference", StringComparison.Ordinal) || syntax.Contains("<bg-layer", StringComparison.Ordinal);

    private static bool IsImageFunction(string name) => name.ToLowerInvariant() is
        "linear-gradient" or "radial-gradient" or "conic-gradient" or "repeating-linear-gradient" or "repeating-radial-gradient" or "repeating-conic-gradient"
        or "image-set" or "-webkit-image-set" or "cross-fade" or "element" or "image" or "url" or "src" or "paint" or "-webkit-gradient"
        or "-webkit-linear-gradient" or "-webkit-radial-gradient";

    private static readonly HashSet<string> NonNegative = new(StringComparer.Ordinal)
    {
        "width", "height", "min-width", "min-height", "max-width", "max-height", "block-size", "inline-size", "min-block-size", "min-inline-size",
        "max-block-size", "max-inline-size", "flex-basis", "background-size", "grid-auto-columns", "grid-auto-rows", "grid-template-columns",
        "grid-template-rows", "animation-iteration-count", "padding-top", "padding-right", "padding-bottom", "padding-left", "padding-block",
        "padding-inline", "padding-block-start", "padding-block-end", "padding-inline-start", "padding-inline-end",
    };

    private static readonly HashSet<string> UnitInterval = new(StringComparer.Ordinal)
    {
        "fill-opacity", "stroke-opacity", "flood-opacity", "stop-opacity", "shape-image-threshold",
    };

    private static readonly HashSet<string> Integers = new(StringComparer.Ordinal) { "order", "z-index", "orphans", "widows", "column-count" };

    /// <summary>
    /// CSS Values 4 §10.9 and the property definitions: a computed number is clamped to the range its grammar allows (so a negative result of a
    /// non-negative grammar is zero), opacity-like properties take a percentage as a number, and integer properties round.
    /// </summary>
    private static CSSNumericValue ClampComputed(string name, CSSNumericValue n, string syntax)
    {
        if (n is not CSSUnitValue u)
        {
            return n;
        }

        if (UnitInterval.Contains(name) && u.Unit is "number" or "percent")
        {
            double v = u.Unit == "percent" ? u.Value / 100 : u.Value;
            return new CSSUnitValue(Math.Clamp(v, 0, 1), "number");
        }

        if (Integers.Contains(name) && u.Unit == "number")
        {
            double r = Math.Round(u.Value, MidpointRounding.AwayFromZero);
            return new CSSUnitValue(name is "orphans" or "widows" or "column-count" ? Math.Max(1, r) : r, "number");
        }

        if (u.Value < 0 && (NonNegative.Contains(name) || syntax.Contains("[0,∞]", StringComparison.Ordinal)))
        {
            return new CSSUnitValue(0, u.Unit);
        }

        return n;
    }

    /// <summary>Whether a property's grammar can hold numbers, percentages or dimensions, so a lone numeric token reifies as a numeric value.</summary>
    private static bool AcceptsNumeric(string name, string syntax) =>
        syntax.Length == 0 || (SyntaxTypes.Of(name) & ~ValueKinds.Transform) != ValueKinds.None;

    // ---------------------------------------------------------------- transforms

    /// <summary>§5.7 "reify a &lt;transform-list&gt;": null when a function is not one of the typed components.</summary>
    private static CSSTransformValue? TransformOf(List<ComponentValue> parts)
    {
        var items = new List<CSSTransformComponent>();
        foreach (ComponentValue cv in parts)
        {
            if (cv.Kind != ComponentValueKind.Function)
            {
                return null;
            }

            CSSTransformComponent? c;
            try
            {
                c = TransformFunction(cv);
            }
            catch (ArgumentException)
            {
                return null;
            }

            if (c is null)
            {
                return null;
            }

            items.Add(c);
        }

        return items.Count == 0 ? null : new CSSTransformValue(items);
    }

    private static CSSTransformComponent? TransformFunction(ComponentValue fn)
    {
        var args = new List<CSSNumericValue>();
        bool none = false;
        foreach (List<ComponentValue> group in SplitCommas(fn.Children))
        {
            if (group.Count == 1 && group[0].IsIdent("none"))
            {
                none = true;
                continue;
            }

            if (group.Count != 1 || NumericOf(group[0], false) is not { } n)
            {
                return null;
            }

            args.Add(n);
        }

        CSSNumericValue Num(double v) => new CSSUnitValue(v, "number");
        CSSNumericValue Px0() => new CSSUnitValue(0, "px");
        string name = fn.Token.Value.ToLowerInvariant();
        int count = args.Count;
        switch (name)
        {
            case "translate" when count is 1 or 2:
                return new CSSTranslate(args[0], count == 2 ? args[1] : Px0());
            case "translatex" when count == 1:
                return new CSSTranslate(args[0], Px0());
            case "translatey" when count == 1:
                return new CSSTranslate(Px0(), args[0]);
            case "translatez" when count == 1:
                return new CSSTranslate(Px0(), Px0(), args[0]);
            case "translate3d" when count == 3:
                return new CSSTranslate(args[0], args[1], args[2]);
            case "scale" when count is 1 or 2:
                return new CSSScale(args[0], count == 2 ? args[1] : args[0]);
            case "scalex" when count == 1:
                return new CSSScale(args[0], Num(1));
            case "scaley" when count == 1:
                return new CSSScale(Num(1), args[0]);
            case "scalez" when count == 1:
                return new CSSScale(Num(1), Num(1), args[0]);
            case "scale3d" when count == 3:
                return new CSSScale(args[0], args[1], args[2]);
            case "rotate" when count == 1:
                return new CSSRotate(args[0]);
            case "rotatex" when count == 1:
                return new CSSRotate(Num(1), Num(0), Num(0), args[0]);
            case "rotatey" when count == 1:
                return new CSSRotate(Num(0), Num(1), Num(0), args[0]);
            case "rotatez" when count == 1:
                return new CSSRotate(Num(0), Num(0), Num(1), args[0]);
            case "rotate3d" when count == 4:
                return new CSSRotate(args[0], args[1], args[2], args[3]);
            case "skew" when count is 1 or 2:
                return new CSSSkew(args[0], count == 2 ? args[1] : new CSSUnitValue(0, "deg"));
            case "skewx" when count == 1:
                return new CSSSkewX(args[0]);
            case "skewy" when count == 1:
                return new CSSSkewY(args[0]);
            case "perspective" when none && count == 0:
                return new CSSPerspective(new CSSKeywordValue("none"));
            case "perspective" when count == 1:
                return new CSSPerspective(args[0]);
            case "matrix" when count == 6:
                return new CSSMatrixComponent(Matrix(args), null);
            case "matrix3d" when count == 16:
                return new CSSMatrixComponent(Matrix(args), null);
            default:
                return null;
        }
    }

    private static DOMMatrixReadOnly Matrix(List<CSSNumericValue> args)
    {
        var values = new List<double>(args.Count);
        foreach (CSSNumericValue a in args)
        {
            if (a is not CSSUnitValue { Unit: "number" } u)
            {
                throw WebErrors.TypeError("A matrix takes numbers.");
            }

            values.Add(u.Value);
        }

        return new DOMMatrixReadOnly(new Union<string, IReadOnlyList<double>>(values));
    }

    // ---------------------------------------------------------------- parse

    /// <summary>
    /// <c>CSSStyleValue.parse</c> and <c>parseAll</c> (§4.1): validates <paramref name="cssText"/> against the property with the CSSOM's own
    /// value grammar, then reifies the serialized value.
    /// </summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for an unknown property or an invalid value.</exception>
    public static List<CSSStyleValue> ParseForProperty(string property, string cssText)
    {
        string name = NormalizeName(property);
        if (name.Length == 0 || !IsValidProperty(name))
        {
            throw WebErrors.TypeError("'" + property + "' is not a CSS property.");
        }

        string value = Canonicalize(name, cssText) ?? throw WebErrors.TypeError("'" + cssText + "' is not a valid value for '" + name + "'.");
        return Reify(name, value, computed: false);
    }

    /// <summary>The serialization the CSSOM keeps for <paramref name="cssText"/> as a value of the property, or null when the value is invalid for it.</summary>
    public static string? Canonicalize(string name, string cssText)
    {
        if (IsCustomName(name))
        {
            return cssText.Trim().Length == 0 ? null : cssText.Trim();
        }

        if (cssText.Trim().Length == 0)
        {
            return null;
        }

        var scratch = new DeclarationBlock();
        if (!scratch.Set(name, cssText, false))
        {
            return null;
        }

        string v = scratch.GetValue(name);
        return v.Length == 0 ? cssText.Trim() : v;
    }
}
