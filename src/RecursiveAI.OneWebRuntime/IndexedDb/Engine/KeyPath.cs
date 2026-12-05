using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>What extracting a key from a value gave (IndexedDB §7.1).</summary>
internal enum ExtractStatus
{
    /// <summary>A key was extracted.</summary>
    Key,
    /// <summary>The value at the path is not a valid key.</summary>
    Invalid,
    /// <summary>The path does not lead to a value.</summary>
    Failure,
}

/// <summary>
/// A key path (IndexedDB §2.5): one string of dot-separated identifiers (or the empty string) or a non-empty list of such strings.
/// Immutable.
/// </summary>
internal sealed class KeyPath
{
    private KeyPath(string? single, string[]? list)
    {
        Single = single;
        List = list;
    }

    /// <summary>The path when it is a string.</summary>
    public string? Single { get; }

    /// <summary>The paths when it is a list.</summary>
    public string[]? List { get; }

    /// <summary>True for a list of paths.</summary>
    public bool IsSequence => List is not null;

    /// <summary>True for the empty string.</summary>
    public bool IsEmptyString => Single is { Length: 0 };

    /// <summary>A string key path, or null when <paramref name="path"/> is not a valid one.</summary>
    public static KeyPath? FromString(string path) => IsValidString(path) ? new KeyPath(path, null) : null;

    /// <summary>A sequence key path, or null when it is empty or a member is not valid.</summary>
    public static KeyPath? FromList(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return null;
        }
        var copy = new string[paths.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            if (!IsValidString(paths[i]))
            {
                return null;
            }
            copy[i] = paths[i];
        }
        return new KeyPath(null, copy);
    }

    /// <summary>IndexedDB §2.5 "valid key path" for a string: empty, or identifiers separated by periods.</summary>
    public static bool IsValidString(string path)
    {
        if (path.Length == 0)
        {
            return true;
        }
        int start = 0;
        while (true)
        {
            int dot = path.IndexOf('.', start);
            int end = dot < 0 ? path.Length : dot;
            if (!IsIdentifierName(path.AsSpan(start, end - start)))
            {
                return false;
            }
            if (dot < 0)
            {
                return true;
            }
            start = dot + 1;
        }
    }

    // ECMA-262 §12.7 IdentifierName: ID_Start or $ or _, then ID_Continue or $ or ZWNJ/ZWJ. Unicode categories stand in for the
    // ID_Start/ID_Continue properties (letters, letter numbers; plus marks, digits and connector punctuation to continue).
    private static bool IsIdentifierName(ReadOnlySpan<char> s)
    {
        if (s.Length == 0)
        {
            return false;
        }
        string str = s.ToString();
        int i = 0;
        bool first = true;
        while (i < s.Length)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(str, i);
            int units = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
            char c = s[i];
            bool start = c == '$' || c == '_' || cat is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
                or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.LetterNumber;
            bool cont = start || c == '\u200C' || c == '\u200D' || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.ConnectorPunctuation;
            if (first ? !start : !cont)
            {
                return false;
            }
            first = false;
            i += units;
        }
        return true;
    }

    /// <summary>The key path as the DOM sees it: a string, or a list of strings.</summary>
    public object ToScriptValue() => Single is not null ? Single : (object)Array.AsReadOnly(List!);

    /// <summary>Stored form: <c>S</c> plus the path, or <c>A</c> plus the paths separated by U+0000 (identifiers never contain it).</summary>
    public string Encode() => Single is not null ? "S" + Single : "A" + string.Join('\0', List!);

    /// <summary>Reads <see cref="Encode"/> output; null for anything else.</summary>
    public static KeyPath? Decode(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }
        if (text[0] == 'S')
        {
            return FromString(text[1..]);
        }
        return text[0] == 'A' ? FromList(text[1..].Split('\0')) : null;
    }

    /// <summary>IndexedDB §7.1 "extract a key from a value using a key path".</summary>
    /// <param name="value">The value.</param>
    /// <param name="model">The value model.</param>
    /// <param name="multiEntry">Convert with the multiEntry rules (array members that are not keys are dropped).</param>
    /// <param name="key">The key when the result is <see cref="ExtractStatus.Key"/>.</param>
    public ExtractStatus Extract(object? value, IIdbValueModel model, bool multiEntry, out Key? key)
    {
        key = null;
        if (Single is not null)
        {
            if (!model.TryEvaluate(value, Single, out var r))
            {
                return ExtractStatus.Failure;
            }
            var c = multiEntry ? model.ToMultiEntryKey(r) : model.ToKey(r);
            if (c.IsInvalid)
            {
                return ExtractStatus.Invalid;
            }
            key = c.Key;
            return ExtractStatus.Key;
        }
        // A list of paths gives an array key; each member is converted with the plain rules (the list form never has multiEntry).
        var items = new Key[List!.Length];
        for (int i = 0; i < items.Length; i++)
        {
            if (!model.TryEvaluate(value, List[i], out var r))
            {
                return ExtractStatus.Failure;
            }
            var c = model.ToKey(r);
            if (c.IsInvalid)
            {
                return ExtractStatus.Invalid;
            }
            items[i] = c.Key!;
        }
        key = Key.FromArray(items);
        return ExtractStatus.Key;
    }

    /// <inheritdoc />
    public override string ToString() => Encode();
}
