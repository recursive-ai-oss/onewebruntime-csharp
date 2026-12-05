using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace RecursiveAI.OneWebRuntime.IdlGen;

/// <summary>
/// Finds the generated partial members that hand-written code implements. The generator emits a not-implemented body for every
/// partial member that has no implementing declaration among the hand-written files, so an implementer only writes the
/// <c>partial</c> declaration in the type's own partial class and re-runs the generator. The scan is lexical: it strips comments and
/// literals, follows braces to know the enclosing type, and reads each declaration that carries the <c>partial</c> modifier.
/// A member is identified by its type, name and normalised parameter types (namespaces, nullable marks and parameter names ignored).
/// </summary>
internal static class ImplementedScanner
{
    private static readonly Regex s_token = new(@"@?[A-Za-z_][A-Za-z_0-9]*|=>|::|\S", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Reads every <c>*.cs</c> file under <paramref name="directory"/> except those in a <c>Generated</c> folder.</summary>
    public static HashSet<string> ScanDirectory(string directory)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(directory, path).Replace('\\', '/');
            if (rel.StartsWith("Generated/", StringComparison.Ordinal) || rel.Contains("/Generated/", StringComparison.Ordinal))
            {
                continue;
            }
            Scan(File.ReadAllText(path), keys);
        }
        return keys;
    }

    /// <summary>Adds the keys of the partial member declarations in <paramref name="source"/> to <paramref name="keys"/>.</summary>
    public static void Scan(string source, HashSet<string> keys)
    {
        var tokens = new List<string>();
        foreach (Match m in s_token.Matches(Blank(source)))
        {
            tokens.Add(m.Value);
        }
        var stack = new List<string?>();
        string? pendingType = null;
        for (int i = 0; i < tokens.Count; i++)
        {
            string t = tokens[i];
            switch (t)
            {
                case "class" or "struct" or "interface" or "record" when i + 1 < tokens.Count && IsIdent(tokens[i + 1]) && !(i > 0 && tokens[i - 1] == "enum"):
                    pendingType = tokens[i + 1];
                    break;
                case "{":
                    stack.Add(pendingType);
                    pendingType = null;
                    break;
                case "}":
                    if (stack.Count > 0)
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }
                    break;
                case ";":
                    pendingType = null;
                    break;
                case "partial":
                    if (stack.Count > 0 && stack[^1] is { } owner && i + 1 < tokens.Count && tokens[i + 1] is not ("class" or "struct" or "interface" or "record"))
                    {
                        i = ReadMember(tokens, i + 1, owner, keys);
                    }
                    break;
            }
        }
    }

    private static bool IsIdent(string t) => t.Length > 0 && (char.IsLetter(t[0]) || t[0] == '_' || t[0] == '@');

    // Reads one member declaration up to its body or terminator and records its key; returns the index of the last token consumed.
    private static int ReadMember(List<string> tokens, int start, string owner, HashSet<string> keys)
    {
        int depth = 0;
        int end = start;
        for (; end < tokens.Count; end++)
        {
            string t = tokens[end];
            if (t is "(" or "[" or "<")
            {
                depth++;
            }
            else if (t is ")" or "]" or ">")
            {
                depth--;
            }
            else if (depth <= 0 && t is ";" or "{" or "=>")
            {
                break;
            }
        }
        var decl = tokens.GetRange(start, end - start);
        end = Math.Min(end, tokens.Count);
        int ev = decl.IndexOf("event");
        int thisIx = decl.IndexOf("this");
        string name;
        string parameters = "-";
        if (ev >= 0)
        {
            name = decl[^1];
        }
        else if (thisIx >= 0 && thisIx + 1 < decl.Count && decl[thisIx + 1] == "[")
        {
            name = "this";
            parameters = Normalize(string.Join(" ", decl.GetRange(thisIx + 2, decl.Count - thisIx - 3)));
        }
        else
        {
            int open = decl.IndexOf("(");
            if (open > 0)
            {
                name = decl[open - 1];
                parameters = Normalize(string.Join(" ", decl.GetRange(open + 1, Math.Max(0, decl.LastIndexOf(")") - open - 1))));
            }
            else if (decl.Count > 0)
            {
                name = decl[^1];
            }
            else
            {
                return end - 1;
            }
        }
        keys.Add(Key(owner, name.TrimStart('@'), parameters));
        return end - 1;
    }

    /// <summary>The identity of a member: <c>Type|Name|ParameterTypes</c>, with <c>-</c> for members that have no parameter list.</summary>
    public static string Key(string type, string name, string normalizedParameters) => type + "|" + name + "|" + normalizedParameters;

    /// <summary>Normalises a parameter list: modifiers, names, defaults, namespaces, nullable marks and spaces removed, types joined by commas.</summary>
    public static string Normalize(string parameterList)
    {
        var parts = new List<string>();
        int depth = 0;
        var sb = new StringBuilder();
        foreach (char c in parameterList)
        {
            if (c is '(' or '<' or '[')
            {
                depth++;
            }
            else if (c is ')' or '>' or ']')
            {
                depth--;
            }
            if (c == ',' && depth == 0)
            {
                parts.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }
        parts.Add(sb.ToString());
        var types = new List<string>();
        foreach (string raw in parts)
        {
            string p = raw.Trim();
            if (p.Length == 0)
            {
                continue;
            }
            int eq = IndexOfDefault(p);
            if (eq >= 0)
            {
                p = p.Substring(0, eq).Trim();
            }
            p = Regex.Replace(p, @"^(?:\[[^\]]*\]\s*)+", "");
            p = Regex.Replace(p, @"^(?:(?:params|in|ref|out|this|scoped|readonly)\s+)+", "");
            Match m = Regex.Match(p, @"^(.*\S)\s+@?[A-Za-z_][A-Za-z_0-9]*$");
            if (m.Success)
            {
                p = m.Groups[1].Value;
            }
            p = Regex.Replace(p, @"global\s*::\s*", "");
            p = Regex.Replace(p, @"(?:\b[A-Za-z_][A-Za-z_0-9]*\s*\.\s*)+", "");
            p = Regex.Replace(p, @"[\s?]", "");
            types.Add(p);
        }
        return types.Count == 0 ? "" : string.Join(",", types);
    }

    private static int IndexOfDefault(string p)
    {
        int depth = 0;
        for (int i = 0; i < p.Length; i++)
        {
            char c = p[i];
            if (c is '(' or '<' or '[')
            {
                depth++;
            }
            else if (c is ')' or '>' or ']')
            {
                depth--;
            }
            else if (c == '=' && depth == 0 && (i + 1 >= p.Length || p[i + 1] != '>'))
            {
                return i;
            }
        }
        return -1;
    }

    // Replaces comments and the contents of string and character literals with spaces, keeping everything else in place.
    private static string Blank(string s)
    {
        var sb = new StringBuilder(s.Length);
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n')
                {
                    i++;
                }
            }
            else if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = e < 0 ? s.Length : e + 2;
                sb.Append(' ');
            }
            else if (c == '"' || c == '\'')
            {
                if (c == '"' && i + 2 < s.Length && s[i + 1] == '"' && s[i + 2] == '"')
                {
                    int e = s.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                    i = e < 0 ? s.Length : e + 3;
                }
                else
                {
                    bool verbatim = i > 0 && s[i - 1] == '@';
                    i++;
                    while (i < s.Length)
                    {
                        if (s[i] == '\\' && !verbatim)
                        {
                            i += 2;
                            continue;
                        }
                        if (s[i] == c)
                        {
                            if (verbatim && i + 1 < s.Length && s[i + 1] == c)
                            {
                                i += 2;
                                continue;
                            }
                            break;
                        }
                        i++;
                    }
                    i++;
                }
                sb.Append(' ');
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }
        return sb.ToString();
    }
}
