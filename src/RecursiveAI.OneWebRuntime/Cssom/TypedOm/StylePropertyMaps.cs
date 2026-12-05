using System;
using System.Collections;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>
/// CSS Typed OM §3 <c>StylePropertyMapReadOnly</c>: a typed view of a declaration block or of an element's computed style. It keeps no
/// declarations of its own; every read looks at the CSSOM's current text and reifies it (§5), so it never goes stale.
/// </summary>
public partial class StylePropertyMapReadOnly
{
    private readonly DeclarationBacking? _source;
    private readonly bool _computed;

    internal StylePropertyMapReadOnly(DeclarationBacking source, bool computed)
        : this()
    {
        _source = source;
        _computed = computed;
    }

    internal DeclarationBacking Source => _source ?? throw new InvalidOperationException("The map has no declarations.");

    /// <summary>§3: a property name as the map looks it up; unknown property names are a <c>TypeError</c>.</summary>
    internal static string Validate(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        string name = TypedValues.NormalizeName(property);
        if (!TypedValues.IsValidProperty(name))
        {
            throw WebErrors.TypeError("'" + property + "' is not a valid CSS property.");
        }

        return name;
    }

    /// <summary>The names in the map, in the order of the declaration block (§3), or the alphabetical longhands for a computed map.</summary>
    internal List<string> Names()
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (Source is BlockBacking block)
        {
            foreach (Declaration d in block.Block.Items)
            {
                if (seen.Add(d.Name) && block.GetValue(d.Name).Length > 0)
                {
                    names.Add(d.Name);
                }
            }

            return names;
        }

        uint n = Source.Length;
        for (uint i = 0; i < n; i++)
        {
            string name = Source.Item(i);
            if (name.Length > 0 && Source.GetValue(name).Length > 0)
            {
                names.Add(name);
            }
        }

        return names;
    }

    internal List<CSSStyleValue> ReifyAll(string name)
    {
        string text = Source.GetValue(name);
        if (text.Length == 0)
        {
            // Every property has a computed value (§3.1). Where the style engine does not report one, the map still answers with a value that has no typed form.
            return _computed && !TypedValues.IsCustomName(name) && Source is ComputedBacking && Source.Length > 0
                ? [new CSSStyleValue(string.Empty) { AssociatedProperty = name }]
                : [];
        }

        return TypedValues.Reify(name, text, _computed);
    }

    /// <summary>Implements <c>size</c> (§3): the number of properties with a value.</summary>
    public virtual partial uint Size => (uint)Names().Count;

    /// <summary>Implements <c>get(property)</c> (§3): the first iteration of the property's value, or null when it has none.</summary>
    /// <param name="property">A property name; case-insensitive except for custom properties.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for a name that is not a CSS property.</exception>
    public virtual partial CSSStyleValue? Get(string property)
    {
        List<CSSStyleValue> all = ReifyAll(Validate(property));
        return all.Count == 0 ? null : all[0];
    }

    /// <summary>Implements <c>getAll(property)</c> (§3): every iteration of the property's value, or an empty list.</summary>
    /// <param name="property">A property name.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for a name that is not a CSS property.</exception>
    public virtual partial IReadOnlyList<CSSStyleValue> GetAll(string property) => ReifyAll(Validate(property));

    /// <summary>Implements <c>has(property)</c> (§3): whether the property has a value.</summary>
    /// <param name="property">A property name.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for a name that is not a CSS property.</exception>
    public virtual partial bool Has(string property) => Source.GetValue(Validate(property)).Length > 0;

    /// <summary>Implements the iterator (§3): each property with its iterations, reified.</summary>
    public virtual partial IEnumerator<KeyValuePair<string, IReadOnlyList<CSSStyleValue>>> GetEnumerator()
    {
        foreach (string name in Names())
        {
            yield return new KeyValuePair<string, IReadOnlyList<CSSStyleValue>>(name, ReifyAll(name));
        }
    }
}

/// <summary>CSS Typed OM §3 <c>StylePropertyMap</c>: the writable map of an element's <c>style</c> attribute or a style rule's block.</summary>
public partial class StylePropertyMap
{
    internal StylePropertyMap(DeclarationBacking source)
        : base(source, false)
    {
    }

    // §3 "create an internal representation": the text of one iteration.
    private static string Represent(string name, Union<CSSStyleValue, string> value)
    {
        if (value.Is2)
        {
            return value.As2();
        }

        CSSStyleValue v = value.As1();
        if (v.AssociatedProperty is { } associated && associated != name)
        {
            throw WebErrors.TypeError("A value read from '" + associated + "' cannot be set on '" + name + "'.");
        }

        // §3 "match a grammar": a numeric value matches what its type matches, a transform value matches <transform-list>.
        if (!TypedValues.IsCustomName(name))
        {
            if (v is CSSNumericValue n && !SyntaxTypes.Accepts(name, SyntaxTypes.KindOf(n)))
            {
                throw WebErrors.TypeError("'" + name + "' does not take " + v + ".");
            }

            if (v is CSSTransformValue && !SyntaxTypes.Accepts(name, ValueKinds.Transform))
            {
                throw WebErrors.TypeError("'" + name + "' does not take a transform list.");
            }
        }

        string text = v.Serialize();
        if (v is CSSUnitValue && !TypedValues.IsCustomName(name) && TypedValues.Canonicalize(name, text) is null)
        {
            // §3: a unit value outside the property's numeric range is wrapped in a CSSMathSum, which the cascade accepts and clamps.
            string wrapped = "calc(" + text + ")";
            if (TypedValues.Canonicalize(name, wrapped) is not null)
            {
                return wrapped;
            }
        }

        return text;
    }

    private static void CheckValues(string name, IReadOnlyList<Union<CSSStyleValue, string>> values)
    {
        foreach (Union<CSSStyleValue, string> v in values)
        {
            if (v.Is1 && v.As1().AssociatedProperty is { } associated && associated != name)
            {
                throw WebErrors.TypeError("A value read from '" + associated + "' cannot be set on '" + name + "'.");
            }
        }
    }

    private static bool IsUnparsed(Union<CSSStyleValue, string> v) => v.Is1 && v.As1() is CSSUnparsedValue;

    private static string Separator(string name) => TypedValues.IsSpaceList(name) ? " " : ", ";

    private static string Checked(string name, string text)
    {
        if (TypedValues.Canonicalize(name, text) is null)
        {
            throw WebErrors.TypeError("'" + text + "' is not a valid value for '" + name + "'.");
        }

        return text;
    }

    /// <summary>Implements <c>set(property, ...values)</c> (§3): replaces the property's value with the values, parsed or checked against its grammar.</summary>
    /// <param name="property">A property name.</param>
    /// <param name="values">One value, or one per iteration of a list-valued property.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for an unknown property, a value the property does not accept, several values for a single-valued property, or a <c>var()</c> value mixed with others.</exception>
    public virtual partial void Set(string property, params IReadOnlyList<Union<CSSStyleValue, string>> values)
    {
        string name = Validate(property);
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count > 1 && !TypedValues.IsListValued(name))
        {
            throw WebErrors.TypeError("'" + name + "' takes a single value.");
        }

        CheckValues(name, values);
        if (values.Count >= 2)
        {
            foreach (Union<CSSStyleValue, string> v in values)
            {
                if (IsUnparsed(v) || (v.Is2 && TypedValues.HasVar(v.As2())))
                {
                    throw WebErrors.TypeError("A value with var() cannot be one of several values.");
                }
            }
        }

        var parts = new List<string>(values.Count);
        foreach (Union<CSSStyleValue, string> v in values)
        {
            parts.Add(Represent(name, v));
        }

        if (parts.Count == 0)
        {
            Source.Remove(name);
            return;
        }

        string text = string.Join(Separator(name), parts);
        if (IsCustomName(name) || !(values.Count == 1 && IsUnparsed(values[0])))
        {
            Checked(name, text);
        }

        Source.Remove(name);
        Source.Set(name, text, false);
    }

    private static bool IsCustomName(string name) => TypedValues.IsCustomName(name);

    /// <summary>Implements <c>append(property, ...values)</c> (§3): adds iterations to the end of a list-valued property.</summary>
    /// <param name="property">A property name.</param>
    /// <param name="values">The iterations to add.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for an unknown or single-valued property, a <c>var()</c> value, an existing value with <c>var()</c> or a CSS-wide keyword, or a value the property does not accept.</exception>
    public virtual partial void Append(string property, params IReadOnlyList<Union<CSSStyleValue, string>> values)
    {
        string name = Validate(property);
        ArgumentNullException.ThrowIfNull(values);
        if (!TypedValues.IsListValued(name))
        {
            throw WebErrors.TypeError("'" + name + "' is not a list-valued property.");
        }

        CheckValues(name, values);
        foreach (Union<CSSStyleValue, string> v in values)
        {
            if (IsUnparsed(v) || (v.Is2 && TypedValues.HasVar(v.As2())) || (v.Is1 && v.As1() is CSSKeywordValue k && TypedValues.IsCssWide(k.Value)) || (v.Is2 && TypedValues.IsCssWide(v.As2())))
            {
                throw WebErrors.TypeError("This value cannot be appended to a list.");
            }
        }

        string existing = Source.GetValue(name);
        if (values.Count == 0)
        {
            return;
        }

        if (existing.Length > 0 && (TypedValues.HasVar(existing) || TypedValues.IsCssWide(existing) || existing == "none"))
        {
            throw WebErrors.TypeError("The current value of '" + name + "' cannot be extended.");
        }

        var parts = new List<string>();
        if (existing.Length > 0)
        {
            parts.Add(existing);
        }

        foreach (Union<CSSStyleValue, string> v in values)
        {
            parts.Add(Represent(name, v));
        }

        string text = Checked(name, string.Join(Separator(name), parts));
        Source.Remove(name);
        Source.Set(name, text, false);
    }

    /// <summary>Implements <c>delete(property)</c> (§3): removes the property, and a shorthand's longhands.</summary>
    /// <param name="property">A property name.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for a name that is not a CSS property.</exception>
    public virtual partial void Delete(string property) => Source.Remove(Validate(property));

    /// <summary>Implements <c>clear()</c> (§3): removes every declaration.</summary>
    public virtual partial void Clear() => Source.CssText = string.Empty;
}
