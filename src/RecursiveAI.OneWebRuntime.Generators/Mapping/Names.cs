using System;
using System.Collections.Generic;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Generators.Mapping;

/// <summary>C# naming rules for generated proxies (documented in docs/proxies.md).</summary>
internal static class Names
{
    private static readonly HashSet<string> s_keywords = new HashSet<string>(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default",
        "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if",
        "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
        "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void",
        "volatile", "while",
    };

    /// <summary>Members that would collide with System.Object or with the proxy base type.</summary>
    private static readonly HashSet<string> s_hideWithNew = new HashSet<string>(StringComparer.Ordinal) { "ToString", "GetHashCode", "GetType", "Finalize", "MemberwiseClone" };
    private static readonly HashSet<string> s_reserved = new HashSet<string>(StringComparer.Ordinal) { "Equals", "ReferenceEquals", "JsHandle" };

    public static bool IsKeyword(string s) => s_keywords.Contains(s);

    /// <summary>True for names that always hide a System.Object member and need the <c>new</c> modifier when declared without parameters.</summary>
    public static bool HidesObjectMember(string csName) => s_hideWithNew.Contains(csName);

    /// <summary>True for names that must be renamed because overloading them would change object equality or break the proxy base.</summary>
    public static bool IsReserved(string csName) => s_reserved.Contains(csName);

    /// <summary>A parameter or local identifier: the TypeScript name made a legal C# identifier, <c>@</c>-escaped when it is a keyword.</summary>
    public static string Parameter(string name)
    {
        string id = Sanitize(name, false);
        if (id.Length == 0) id = "arg";
        if (char.IsDigit(id[0])) id = "_" + id;
        return s_keywords.Contains(id) ? "@" + id : id;
    }

    /// <summary>A member or type name: first letter upper-cased, other characters kept, separators removed (<c>aria-label</c> → <c>AriaLabel</c>).</summary>
    public static string Pascal(string name)
    {
        string id = Sanitize(name, true);
        if (id.Length == 0) return "_";
        if (char.IsDigit(id[0])) id = "_" + id;
        return id;
    }

    private static string Sanitize(string name, bool pascal)
    {
        var sb = new StringBuilder(name.Length);
        bool upperNext = pascal;
        foreach (char c in name)
        {
            if (char.IsLetterOrDigit(c) || c == '_' && sb.Length > 0)
            {
                sb.Append(upperNext ? char.ToUpperInvariant(c) : c);
                upperNext = false;
            }
            else if (c == '_' && sb.Length == 0)
            {
                // A leading underscore marks a private convention; drop it and capitalise what follows.
                upperNext = pascal;
            }
            else if (c == '$') { sb.Append(upperNext ? "Dollar" : "$"); upperNext = false; }
            else upperNext = pascal;
        }
        return sb.ToString().Replace("$", "Dollar");
    }

    /// <summary>The C# event name for a DOM event type: <c>sl-change</c> → <c>SlChange</c>, <c>click</c> → <c>Click</c>.</summary>
    public static string EventName(string eventType)
    {
        var sb = new StringBuilder();
        foreach (string part in eventType.Split(Seps.Dash, StringSplitOptions.RemoveEmptyEntries))
        {
            sb.Append(char.ToUpperInvariant(part[0]));
            sb.Append(part, 1, part.Length - 1);
        }
        string s = sb.ToString();
        if (s.Length == 0) return "Event_";
        return char.IsDigit(s[0]) ? "_" + s : s;
    }

    /// <summary>A C# enum member name for a string or number value: <c>no-cors</c> → <c>NoCors</c>, <c>""</c> → <c>Empty</c>, <c>2d</c> → <c>_2d</c>.</summary>
    public static string EnumMember(string value)
    {
        if (value.Length == 0) return "Empty";
        var sb = new StringBuilder();
        foreach (string part in value.Split(Seps.Dash, StringSplitOptions.RemoveEmptyEntries))
        {
            bool allUpper = part.Length > 1 && IsAllUpper(part);
            sb.Append(char.ToUpperInvariant(part[0]));
            string rest = part.Substring(1);
            sb.Append(allUpper ? rest.ToLowerInvariant() : rest);
        }
        var id = new StringBuilder();
        foreach (char c in sb.ToString()) if (char.IsLetterOrDigit(c) || c == '_') id.Append(c);
        if (id.Length == 0) return "Value";
        return char.IsDigit(id[0]) ? "_" + id : id.ToString();
    }

    private static bool IsAllUpper(string s)
    {
        foreach (char c in s) if (char.IsLetter(c) && !char.IsUpper(c)) return false;
        return true;
    }

    /// <summary>Escapes text for an XML documentation comment.</summary>
    public static string Xml(string text)
    {
        return text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    }

    /// <summary>The facade class name for a package: <c>@shoelace-style/shoelace</c> → <c>Shoelace</c>, <c>date-fns</c> → <c>DateFns</c>, <c>chart.js</c> → <c>ChartJs</c>.</summary>
    public static string FacadeNameFor(string package)
    {
        string last = package;
        int slash = package.LastIndexOf('/');
        if (slash >= 0) last = package.Substring(slash + 1);
        return Pascal(PascalWords(last.Replace('-', '_').Replace('.', '_')));
    }

    private static string PascalWords(string s)
    {
        var sb = new StringBuilder();
        foreach (string part in s.Split(Seps.Underscore, StringSplitOptions.RemoveEmptyEntries))
        {
            sb.Append(char.ToUpperInvariant(part[0]));
            sb.Append(part, 1, part.Length - 1);
        }
        return sb.ToString();
    }

    /// <summary>The first paragraph of a JSDoc comment body, without tags, as plain text; null when empty.</summary>
    public static string? DocSummary(string? doc)
    {
        if (doc == null) return null;
        var sb = new StringBuilder();
        foreach (string raw in doc.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("*", StringComparison.Ordinal)) line = line.Substring(1).Trim();
            if (line.StartsWith("@", StringComparison.Ordinal))
            {
                if (sb.Length == 0 && line.StartsWith("@summary ", StringComparison.Ordinal)) { sb.Append(line.Substring(9)); continue; }
                if (sb.Length > 0) break;
                continue;
            }
            if (line.Length == 0) { if (sb.Length > 0) break; continue; }
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(line);
        }
        string text = sb.ToString().Trim();
        return text.Length == 0 ? null : (text.Length > 600 ? text.Substring(0, 600) + "…" : text);
    }
}
