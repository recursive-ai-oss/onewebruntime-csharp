using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneHtml.Css;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>
/// CSS Typed OM §4 <c>CSSStyleValue</c>: the base of every typed CSS value. An instance of exactly this class is a value the typed
/// model has no richer representation for (§5): it keeps the text it was parsed from and serializes as that text.
/// </summary>
public partial class CSSStyleValue
{
    private readonly string? _source;

    /// <summary>A value with no typed representation, keeping the text it came from.</summary>
    internal CSSStyleValue(string source)
        : this()
    {
        _source = source;
    }

    /// <summary>The text of a base-class value; subclasses serialize from their own parts (§6).</summary>
    internal virtual string Serialize() => _source ?? string.Empty;

    /// <summary>The property this value was read for, when it came from a style map; <see cref="StylePropertyMap"/> checks it before storing the value on another property (§5.2 step 3).</summary>
    internal string? AssociatedProperty { get; set; }

    /// <summary>Implements the stringifier (§6): the serialization of the value.</summary>
    public override partial string ToString() => Serialize();

    /// <summary>
    /// Implements <c>CSSStyleValue.parse(property, cssText)</c> (§4.1): the first value of <paramref name="cssText"/> parsed for the property.
    /// </summary>
    /// <param name="property">A property name or custom property name; case-insensitive except for custom properties.</param>
    /// <param name="cssText">A value of that property.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for an unknown property or a value the property does not accept.</exception>
    public static partial CSSStyleValue Parse(string property, string cssText)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(cssText);
        return TypedValues.ParseForProperty(property, cssText)[0];
    }

    /// <summary>Implements <c>CSSStyleValue.parseAll(property, cssText)</c> (§4.1): every value of a list-valued property, or one value.</summary>
    /// <param name="property">A property name.</param>
    /// <param name="cssText">A value of that property.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for an unknown property or a value the property does not accept.</exception>
    public static partial IReadOnlyList<CSSStyleValue> ParseAll(string property, string cssText)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(cssText);
        return TypedValues.ParseForProperty(property, cssText);
    }
}

/// <summary>CSS Typed OM §4.3 <c>CSSKeywordValue</c>: an identifier.</summary>
public partial class CSSKeywordValue
{
    private string _value = string.Empty;

    private partial void Construct(string value) => Value = value;

    /// <summary>Implements <c>value</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for the empty string.</exception>
    public virtual partial string Value
    {
        get => _value;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length == 0)
            {
                throw WebErrors.TypeError("A CSSKeywordValue needs a non-empty keyword.");
            }

            _value = value;
        }
    }

    /// <summary>§6.2: the keyword as written (for values built from script, not escaped).</summary>
    internal override string Serialize() => _value;
}

/// <summary>CSS Typed OM §4.2 <c>CSSVariableReferenceValue</c>: a <c>var()</c> reference.</summary>
public partial class CSSVariableReferenceValue
{
    private string _variable = string.Empty;
    private CSSUnparsedValue? _fallback;

    private partial void Construct(string variable, CSSUnparsedValue? fallback)
    {
        Variable = variable;
        _fallback = fallback;
    }

    /// <summary>Implements <c>variable</c>: a custom property name.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> when the name does not start with two dashes.</exception>
    public virtual partial string Variable
    {
        get => _variable;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!value.StartsWith("--", StringComparison.Ordinal))
            {
                throw WebErrors.TypeError("The variable name '" + value + "' is not a custom property name.");
            }

            _variable = value;
        }
    }

    /// <summary>Implements <c>fallback</c>: the values after the comma of <c>var()</c>, or null.</summary>
    public virtual partial CSSUnparsedValue? Fallback => _fallback;
}

/// <summary>CSS Typed OM §4.2 <c>CSSUnparsedValue</c>: tokens kept as text with <c>var()</c> references pulled out.</summary>
public partial class CSSUnparsedValue
{
    private readonly List<Union<string, CSSVariableReferenceValue>> _members = [];

    private partial void Construct(IReadOnlyList<Union<string, CSSVariableReferenceValue>> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        _members.AddRange(members);
    }

    /// <summary>Appends a fragment while building from parsed text.</summary>
    internal void AddInternal(Union<string, CSSVariableReferenceValue> member) => _members.Add(member);

    /// <summary>Implements <c>length</c>: the number of fragments.</summary>
    public virtual partial uint Length => (uint)_members.Count;

    /// <summary>Implements the indexed getter and setter (§4.2): setting the index one past the end appends; further out is a <c>RangeError</c>.</summary>
    /// <param name="index">Zero-based.</param>
    /// <exception cref="ArgumentOutOfRangeException">The getter past the end (script sees <c>undefined</c>); the setter more than one past the end (a <c>RangeError</c>).</exception>
    public virtual partial Union<string, CSSVariableReferenceValue> this[uint index]
    {
        get => index < _members.Count ? _members[(int)index] : throw new ArgumentOutOfRangeException(nameof(index));
        set
        {
            if (index < _members.Count)
            {
                _members[(int)index] = value;
            }
            else if (index == _members.Count)
            {
                _members.Add(value);
            }
            else
            {
                throw WebErrors.RangeError("The index " + index + " is past the end of the list.");
            }
        }
    }

    /// <summary>Implements the iterator: the fragments in order.</summary>
    public virtual partial IEnumerator<Union<string, CSSVariableReferenceValue>> GetEnumerator() => _members.GetEnumerator();

    // Script can put a value inside itself, and share one value many times over, so both are bounded.
    private const int MaxSerializedParts = 1 << 22;
    private const int MaxSerializedLength = 1 << 26;

    /// <summary>§6.1: the fragments concatenated, a reference serialized as <c>var()</c>.</summary>
    /// <returns>The empty string for a value that contains itself (observed in Chrome).</returns>
    /// <exception cref="ArgumentOutOfRangeException">A <c>RangeError</c> when the text would be too long.</exception>
    internal override string Serialize()
    {
        var sb = new StringBuilder();
        var open = new HashSet<CSSUnparsedValue>(ReferenceEqualityComparer.Instance);
        // Fallbacks nest as deeply as script likes, so the walk keeps its own stack: text to write, a value to enter, or one to leave.
        var work = new Stack<(string? Text, CSSUnparsedValue? Value, bool Leaving)>();
        work.Push((null, this, false));
        int parts = 0;
        while (work.TryPop(out (string? Text, CSSUnparsedValue? Value, bool Leaving) next))
        {
            if (++parts > MaxSerializedParts || sb.Length > MaxSerializedLength)
            {
                throw WebErrors.RangeError("The value is too large to serialize.");
            }

            if (next.Value is not { } value)
            {
                sb.Append(next.Text);
                continue;
            }

            if (next.Leaving)
            {
                open.Remove(value);
                continue;
            }

            if (!open.Add(value))
            {
                return string.Empty;
            }

            work.Push((null, value, true));
            for (int i = value._members.Count - 1; i >= 0; i--)
            {
                Union<string, CSSVariableReferenceValue> member = value._members[i];
                if (member.Is1)
                {
                    work.Push((member.As1(), null, false));
                    continue;
                }

                CSSVariableReferenceValue reference = member.As2();
                work.Push((")", null, false));
                if (reference.Fallback is { } fallback)
                {
                    work.Push((null, fallback, false));
                    work.Push((", ", null, false));
                }

                work.Push(("var(" + reference.Variable, null, false));
            }
        }

        return sb.ToString();
    }
}

/// <summary>CSS Typed OM §4.5 <c>CSSImageValue</c>: an opaque <c>&lt;image&gt;</c>; it serializes as the CSS it was read from.</summary>
public partial class CSSImageValue
{
    internal CSSImageValue(string css)
        : base(css)
    {
    }
}
