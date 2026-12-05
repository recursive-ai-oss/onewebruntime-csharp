using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneWebRuntime.Build.Js;

/// <summary>How the converter reaches a module a CommonJS file requires.</summary>
/// <param name="ImportSpecifier">The specifier to write in the generated <c>import</c>: a relative path to the (converted) file or a bare specifier the import map resolves.</param>
/// <param name="ExportNames">The export names of the target, used when the file re-exports it. Evaluated on demand.</param>
internal sealed record CjsTarget(string ImportSpecifier, Func<IReadOnlyList<string>> ExportNames);

/// <summary>The services the converter needs from the package graph.</summary>
internal interface ICjsHost
{
    /// <summary>Resolves a literal <c>require</c> specifier; null when the module does not exist or is not available in the browser (the call then throws when run).</summary>
    CjsTarget? ResolveRequire(string specifier, int line);

    /// <summary>Reports a <c>require</c> whose argument is not a string literal.</summary>
    void DynamicRequire(int line);
}

/// <summary>The converted module and what was learned about it.</summary>
internal sealed class CjsResult
{
    public required string Code { get; init; }

    /// <summary>The names exported as ES module named exports, sorted.</summary>
    public required IReadOnlyList<string> ExportNames { get; init; }
}

/// <summary>
/// Turns a CommonJS file into an ES module (Node.js module docs for the CommonJS semantics; ECMA-262 §16.2 for the result).
/// The body runs once inside a function, <c>module.exports</c> becomes the default export (or its <c>default</c> when the file sets
/// <c>__esModule</c>), the names found by static analysis become named exports, and every literal <c>require</c> becomes a hoisted import.
/// Named exports are snapshots taken after the body ran, as with Node's CommonJS named-export detection.
/// </summary>
internal static class CjsConverter
{
    private static readonly string[] ReExportHelpers = ["__exportStar", "__export", "__reExport"];

    public static CjsResult Convert(JsSource.Parsed parsed, string moduleUrlHint, ICjsHost host)
    {
        string text = parsed.Text;
        Program program = parsed.Result.Program;
        var names = new SortedSet<string>(StringComparer.Ordinal);
        var starSources = new List<string>(); // specifiers whose exports are re-exported
        var varRequires = new Dictionary<string, string>(StringComparer.Ordinal);
        var pendingKeysForEach = new List<string>(); // identifiers whose keys are copied onto exports
        bool usesFilename = text.Contains("__filename", StringComparison.Ordinal);
        bool usesDirname = text.Contains("__dirname", StringComparison.Ordinal);

        // Top-level `this` is `exports`; a `this.x = ...` inside an ordinary function is not.
        var plainFunctions = new List<(int Start, int End)>();
        var thisAssignments = new List<(int At, string Name)>();

        // Pass 1: export names. Shadowing of `exports` is ignored on purpose: UMD and Rollup wrappers pass the real exports object into a function.
        AstWalker.Walk(program, n =>
        {
            switch (n)
            {
                case FunctionNode { IsArrow: false } fn:
                    plainFunctions.Add((fn.Start, fn.End));
                    break;
                case AssignmentExpression { Operator: AssignOp.Assign } a:
                    if (a.Left is MemberExpression { Object: ThisExpression } thisTarget && MemberName(thisTarget) is string tn)
                    {
                        thisAssignments.Add((a.Start, tn));
                    }

                    if (a.Left is MemberExpression target)
                    {
                        if (IsExportsObject(target.Object) && MemberName(target) is string nm)
                        {
                            names.Add(nm);
                        }
                        else if (IsModuleExports(target) && !target.Computed)
                        {
                            CollectFromValue(a.Right);
                        }
                    }

                    break;
                case CallExpression c:
                    if (c.Callee is MemberExpression { Object: Identifier { Name: "Object" }, Property: Identifier { Name: "defineProperty" }, Computed: false } && c.Arguments.Count >= 2 && IsExportsObject(c.Arguments[0]) && c.Arguments[1] is StringLiteral dn)
                    {
                        names.Add(dn.Value);
                    }
                    else if (c.Callee is MemberExpression { Object: Identifier { Name: "Object" }, Property: Identifier { Name: "assign" }, Computed: false } && c.Arguments.Count >= 2 && IsExportsObject(c.Arguments[0]))
                    {
                        for (int i = 1; i < c.Arguments.Count; i++)
                        {
                            if (c.Arguments[i] is Expression ax)
                            {
                                CollectFromValue(ax);
                            }
                        }
                    }
                    else if (CalleeName(c.Callee) is string cn && Array.IndexOf(ReExportHelpers, cn) >= 0)
                    {
                        foreach (Node arg in c.Arguments)
                        {
                            if (arg is Expression ex)
                            {
                                if (cn == "__export" && c.Arguments.Count == 2 && ReferenceEquals(arg, c.Arguments[1]) && IsExportsObject(c.Arguments[0]))
                                {
                                    CollectFromValue(ex);
                                }
                                else if (RequireSpecifier(ex) is string s)
                                {
                                    starSources.Add(s);
                                }
                            }
                        }
                    }
                    else if (c.Callee is MemberExpression { Property: Identifier { Name: "forEach" }, Computed: false, Object: CallExpression { Callee: MemberExpression { Object: Identifier { Name: "Object" }, Property: Identifier { Name: "keys" } }, Arguments: [Identifier keyed] } }
                             && text.AsSpan(c.Start, c.End - c.Start).Contains("exports", StringComparison.Ordinal))
                    {
                        pendingKeysForEach.Add(keyed.Name);
                    }

                    break;
                case VariableDeclarator { Id: Identifier vid, Init: Expression init }:
                    if (FirstRequire(init) is string rs)
                    {
                        varRequires[vid.Name] = rs;
                    }

                    break;
            }

            return true;
        });

        foreach (var (at, tn) in thisAssignments)
        {
            if (!plainFunctions.Exists(f => at >= f.Start && at < f.End))
            {
                names.Add(tn);
            }
        }

        foreach (string id in pendingKeysForEach)
        {
            if (varRequires.TryGetValue(id, out string? spec))
            {
                starSources.Add(spec);
            }
        }

        // Pass 2: the require calls. A function that declares its own `require` is left alone.
        var edits = new TextEdits();
        var imports = new List<string>();
        var importIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var targets = new Dictionary<string, CjsTarget?>(StringComparer.Ordinal);
        CjsTarget? Target(string spec, int line)
        {
            if (!targets.TryGetValue(spec, out CjsTarget? t))
            {
                targets[spec] = t = host.ResolveRequire(spec, line);
            }

            return t;
        }

        AstWalker.Walk(program, n =>
        {
            if (n is FunctionNode f && AstWalker.Declares(f, ["require"]))
            {
                return false;
            }

            if (n is CallExpression { Callee: Identifier { Name: "require" } } c)
            {
                if (c.Arguments.Count == 1 && c.Arguments[0] is Expression arg && LiteralString(arg) is string spec)
                {
                    int line = JsSource.Line(parsed.Result, c.Start);
                    CjsTarget? t = Target(spec, line);
                    if (t is null)
                    {
                        edits.Replace(c.Start, c.End, "__owr_missing(" + Quote(spec) + ")");
                    }
                    else
                    {
                        if (!importIndex.TryGetValue(t.ImportSpecifier, out int idx))
                        {
                            importIndex[t.ImportSpecifier] = idx = imports.Count;
                            imports.Add(t.ImportSpecifier);
                        }

                        edits.Replace(c.Start, c.End, "__owr_req(__owr_r" + idx.ToString(CultureInfo.InvariantCulture) + ")");
                    }
                }
                else
                {
                    host.DynamicRequire(JsSource.Line(parsed.Result, c.Start));
                }

                return true;
            }

            return true;
        });

        foreach (string s in starSources)
        {
            if (Target(s, 0) is CjsTarget t)
            {
                foreach (string nm in t.ExportNames())
                {
                    names.Add(nm);
                }
            }
        }

        names.Remove("default");
        names.Remove("__esModule");
        names.Remove("__owr_exports");
        names.RemoveWhere(n => !IsIdentifierName(n));

        string body = edits.Apply(text);
        var sb = new StringBuilder(body.Length + 1024);
        for (int i = 0; i < imports.Count; i++)
        {
            sb.Append("import * as __owr_r").Append(i.ToString(CultureInfo.InvariantCulture)).Append(" from ").Append(Quote(imports[i])).Append(";\n");
        }

        sb.Append("const __owr_req = (n) => (\"__owr_exports\" in n ? n.__owr_exports : n);\n");
        sb.Append("const __owr_missing = (id) => { const e = new Error(\"Cannot find module '\" + id + \"'\"); e.code = \"MODULE_NOT_FOUND\"; throw e; };\n");
        sb.Append("const require = (id) => __owr_missing(id);\n");
        sb.Append("const module = { exports: {} };\n");
        sb.Append("const exports = module.exports;\n");
        if (usesFilename)
        {
            sb.Append("const __filename = new URL(import.meta.url).pathname;\n");
        }

        if (usesDirname)
        {
            sb.Append("const __dirname = new URL(\".\", import.meta.url).pathname.replace(/\\/$/, \"\");\n");
        }

        sb.Append("(function () {\n").Append(body).Append("\n}).call(exports);\n");
        sb.Append("const __owr_m = module.exports;\n");
        sb.Append("const __owr_i = __owr_m !== null && (typeof __owr_m === \"object\" || typeof __owr_m === \"function\") && __owr_m.__esModule === true && \"default\" in __owr_m;\n");
        sb.Append("export default __owr_i ? __owr_m.default : __owr_m;\n");
        int k = 0;
        var exportList = new List<string>();
        foreach (string nm in names)
        {
            string local = "__owr_n" + (k++).ToString(CultureInfo.InvariantCulture);
            sb.Append("const ").Append(local).Append(" = __owr_m == null ? undefined : __owr_m[").Append(Quote(nm)).Append("];\n");
            exportList.Add(local + " as " + nm);
        }

        exportList.Add("__owr_m as __owr_exports");
        sb.Append("export { ").AppendJoin(", ", exportList).Append(" };\n");
        _ = moduleUrlHint;
        return new CjsResult { Code = sb.ToString(), ExportNames = [.. names] };

        void CollectFromValue(Expression v)
        {
            switch (v)
            {
                case ObjectLiteral o:
                    foreach (Node pn in o.Properties)
                    {
                        if (pn is Property { Computed: false } p)
                        {
                            if (p.Key is Identifier ki)
                            {
                                names.Add(ki.Name);
                            }
                            else if (p.Key is StringLiteral ks)
                            {
                                names.Add(ks.Value);
                            }
                        }
                        else if (pn is SpreadElement { Argument: Expression sp } && RequireSpecifier(sp) is string ss)
                        {
                            starSources.Add(ss);
                        }
                    }

                    break;
                default:
                    if (RequireSpecifier(v) is string s)
                    {
                        starSources.Add(s);
                    }

                    break;
            }
        }
    }

    private static string? CalleeName(Expression callee) => callee switch
    {
        Identifier i => i.Name,
        MemberExpression { Computed: false, Property: Identifier p } => p.Name,
        _ => null,
    };

    private static bool IsModuleExports(MemberExpression m) =>
        m is { Computed: false, Object: Identifier { Name: "module" }, Property: Identifier { Name: "exports" } };

    private static bool IsExportsObject(Node n) => n switch
    {
        Identifier { Name: "exports" } => true,
        MemberExpression m => IsModuleExports(m),
        _ => false,
    };

    private static string? MemberName(MemberExpression m) => !m.Computed
        ? (m.Property as Identifier)?.Name
        : (m.Property as StringLiteral)?.Value;

    private static string? LiteralString(Expression e) => e switch
    {
        StringLiteral s => s.Value,
        TemplateLiteral { Expressions.Count: 0, Quasis.Count: 1 } t => t.Quasis[0].Cooked,
        _ => null,
    };

    /// <summary>The specifier when the expression is <c>require("x")</c>, possibly wrapped in a call such as <c>__toESM(require("x"))</c>.</summary>
    private static string? RequireSpecifier(Expression e)
    {
        if (e is CallExpression { Callee: Identifier { Name: "require" } } c && c.Arguments.Count == 1 && c.Arguments[0] is Expression a)
        {
            return LiteralString(a);
        }

        if (e is CallExpression w && w.Arguments.Count >= 1 && w.Arguments[0] is Expression first && w.Callee is Identifier or MemberExpression)
        {
            return RequireSpecifier(first);
        }

        return null;
    }

    private static string? FirstRequire(Expression init) => RequireSpecifier(init);

    private static bool IsIdentifierName(string s)
    {
        if (s.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool ok = char.IsAsciiLetter(c) || c is '_' or '$' || (c > 127 && char.IsLetter(c)) || (i > 0 && (char.IsAsciiDigit(c) || (c > 127 && char.IsLetterOrDigit(c))));
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A JavaScript string literal for <paramref name="s"/>.</summary>
    internal static string Quote(string s)
    {
        var sb = new StringBuilder(s.Length + 2).Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\u2028': sb.Append("\\u2028"); break;
                case '\u2029': sb.Append("\\u2029"); break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        return sb.Append('"').ToString();
    }
}
