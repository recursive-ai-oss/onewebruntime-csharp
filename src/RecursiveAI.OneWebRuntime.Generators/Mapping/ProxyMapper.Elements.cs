using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Generators.Manifest;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;

namespace RecursiveAI.OneWebRuntime.Generators.Mapping;

internal sealed partial class ProxyMapper
{
    private string PackageRoot => ModuleResolver.Dir(_options.AnchorFile);

    private sealed class ElementPlan
    {
        public Symbol? Symbol;
        public CemElement? Cem;
        public string? Tag;
    }

    private readonly List<ElementPlan> _plans = new List<ElementPlan>();

    /// <summary>Finds the custom elements: from the manifest when the package ships one, else from the global tag-name map the declarations augment.</summary>
    private void DiscoverElements(List<KeyValuePair<string, Scope>> scopes)
    {
        var done = new HashSet<Symbol>();
        if (_options.Manifest != null)
        {
            foreach (var el in _options.Manifest.Elements)
            {
                if (el.TagName == null) continue;
                var sym = FindElementSymbol(el, scopes);
                if (sym != null && !done.Add(sym)) continue;
                if (sym != null) MarkElement(sym);
                _plans.Add(new ElementPlan { Symbol = sym, Cem = el, Tag = el.TagName });
            }
        }
        foreach (var kv in _tagMap)
        {
            if (!(kv.Value.Key is TypeReference r)) continue;
            var sym = ResolveTypeEntity(kv.Value.Value, r.Name);
            if (sym == null || done.Contains(sym)) continue;
            if (!sym.Declarations.Any(d => d.Node is ClassDeclaration && ModuleResolver.PackageNameOf(d.Scope.File.Path) == _options.Package)) continue;
            done.Add(sym);
            MarkElement(sym);
            _plans.Add(new ElementPlan { Symbol = sym, Tag = kv.Key });
        }
    }

    /// <summary>Marks a class and every class it extends inside the declarations as an element, so an element never derives from a non-element proxy.</summary>
    private void MarkElement(Symbol sym)
    {
        for (int guard = 0; sym != null && guard < 32; guard++)
        {
            if (!_elementSymbols.Add(sym)) return;
            var cls = sym.Declarations.Select(d => new KeyValuePair<ClassDeclaration?, Declaration>(d.Node as ClassDeclaration, d)).FirstOrDefault(x => x.Key?.Extends != null);
            if (cls.Key == null) return;
            var b = ResolveTypeEntity(cls.Value.Scope, cls.Key.Extends!.Name);
            if (b == null || !b.Declarations.Any(d => d.Node is ClassDeclaration)) return;
            sym = b;
        }
    }

    private void ApplyElements(List<KeyValuePair<string, Scope>> scopes)
    {
        foreach (var plan in _plans)
        {
            if (plan.Symbol == null) { BuildManifestOnlyElement(plan.Cem!, scopes); continue; }
            var sym = plan.Symbol;
            var ctx = new TypeCtx { Scope = sym.Declarations[0].Scope, Hint = Names.Pascal(sym.Name) };
            DeclRef(sym, new List<TsType>(), ctx);
            if (!_declByKey.TryGetValue(sym, out var decl)) continue;
            var d = decl;
            if (plan.Cem != null) { var e = plan.Cem; _queue.Enqueue(() => ApplyManifest(d, e, sym)); }
            else { string tag = plan.Tag!; _queue.Enqueue(() => ApplyTagFromMap(d, sym, tag)); }
        }
    }

    private Symbol? FindElementSymbol(CemElement el, List<KeyValuePair<string, Scope>> scopes)
    {
        foreach (var s in scopes)
        {
            var found = _program.Resolve(_program.GetExport(s.Value, el.ClassName));
            if (found != null && found.Declarations.Any(d => d.Node is ClassDeclaration)) return found;
        }
        string p = el.ModulePath.TrimStart('/');
        if (p.StartsWith("./", StringComparison.Ordinal)) p = p.Substring(2);
        foreach (string ext in new[] { ".js", ".ts", ".mjs" }) if (p.EndsWith(ext, StringComparison.Ordinal)) { p = p.Substring(0, p.Length - ext.Length); break; }
        string root = PackageRoot;
        var candidates = new List<string> { root + "/" + p + ".d.ts", root + "/dist/" + p + ".d.ts", root + "/" + p + ".component.d.ts", root + "/dist/" + p + ".component.d.ts" };
        if (p.StartsWith("src/", StringComparison.Ordinal)) candidates.Add(root + "/" + p.Substring(4) + ".d.ts");
        foreach (string c in candidates)
        {
            var scope = _program.LoadModule(ModuleResolver.Normalize(c));
            if (scope == null) continue;
            var sym = _program.Resolve(_program.GetExport(scope, el.ClassName)) ?? _program.Resolve(_program.GetExport(scope, "default"));
            if (sym != null && sym.Declarations.Any(d => d.Node is ClassDeclaration cd && cd.Name == el.ClassName)) return sym;
        }
        return null;
    }

    private void ApplyTagFromMap(CsDecl decl, Symbol sym, string tag)
    {
        decl.Tag = tag;
        decl.ElementModule = _options.Package;
        decl.Abstract = false;
        var cls = sym.Declarations.Select(d => d.Node).OfType<ClassDeclaration>().FirstOrDefault();
        var ctx = new TypeCtx { Scope = sym.Declarations[0].Scope, Hint = decl.Name };
        foreach (var ev in EventsFromDoc(cls?.Doc)) AddEvent(decl, ev.Key, ev.Value, null, ctx);
        FillNamedLists(decl, cls?.Doc);
    }

    private static List<KeyValuePair<string, string?>> EventsFromDoc(string? doc) => TaggedLines(doc, "event", "fires");

    private static List<KeyValuePair<string, string?>> TaggedLines(string? doc, params string[] tags)
    {
        var list = new List<KeyValuePair<string, string?>>();
        if (doc == null) return list;
        foreach (string raw in doc.Split('\n'))
        {
            string line = raw.Trim().TrimStart('*').Trim();
            foreach (string tag in tags)
            {
                if (!line.StartsWith("@" + tag + " ", StringComparison.Ordinal)) continue;
                string rest = line.Substring(tag.Length + 2).Trim();
                int dash = rest.IndexOf(" - ", StringComparison.Ordinal);
                string name = dash >= 0 ? rest.Substring(0, dash).Trim() : rest.Split(' ')[0];
                string? desc = dash >= 0 ? rest.Substring(dash + 3).Trim() : null;
                if (name.Length > 0) list.Add(new KeyValuePair<string, string?>(name, desc));
            }
        }
        return list;
    }

    private static void FillNamedLists(CsDecl decl, string? doc)
    {
        foreach (var kv in TaggedLines(doc, "slot")) decl.Slots.Add(kv);
        foreach (var kv in TaggedLines(doc, "csspart")) decl.Parts.Add(kv);
        foreach (var kv in TaggedLines(doc, "cssprop", "cssproperty")) decl.CssProperties.Add(kv);
    }

    private void ApplyManifest(CsDecl decl, CemElement el, Symbol sym)
    {
        decl.Tag = el.TagName;
        decl.ElementModule = _options.Package;
        decl.Abstract = false;
        decl.Deprecated = el.Deprecated;
        if (decl.Doc == null) decl.Doc = Names.DocSummary(el.Summary ?? el.Description);
        var ctx = new TypeCtx { Scope = sym.Declarations[0].Scope, Hint = decl.Name };
        foreach (var s in el.Slots) decl.Slots.Add(new KeyValuePair<string, string?>(s.Name, s.Description));
        foreach (var s in el.CssParts) decl.Parts.Add(new KeyValuePair<string, string?>(s.Name, s.Description));
        foreach (var s in el.CssProperties) decl.CssProperties.Add(new KeyValuePair<string, string?>(s.Name, s.Description));
        foreach (var ev in el.Events) AddEvent(decl, ev.Name, ev.Description, ev.TypeText, ctx);
        foreach (var a in el.Attributes)
        {
            if (a.FieldName == null) continue;
            var prop = decl.Members.FirstOrDefault(m => m.Kind == CsMemberKind.Property && m.JsName == a.FieldName && !m.Static);
            if (prop != null) { prop.Attribute = a.Name; if (prop.Doc == null) prop.Doc = Names.DocSummary(a.Description); }
        }
    }

    private void BuildManifestOnlyElement(CemElement el, List<KeyValuePair<string, Scope>> scopes)
    {
        if (_result.Types.Count >= _options.MaxTypes) return;
        var scope = scopes.Count > 0 ? scopes[0].Value : _program.Global;
        var decl = new CsDecl
        {
            Kind = CsKind.Element,
            Name = AllocateTypeName(el.ClassName),
            Tag = el.TagName,
            ElementModule = _options.Package,
            Doc = Names.DocSummary(el.Summary ?? el.Description),
            Deprecated = el.Deprecated,
        };
        _result.Types.Add(decl);
        var ctx = new TypeCtx { Scope = scope, Hint = decl.Name, ThisType = decl.Name };
        if (el.SuperclassName != null)
        {
            var b = _program.Resolve(_program.GetExport(scope, el.SuperclassName));
            if (b != null && b.Declarations.Any(d => d.Node is ClassDeclaration))
            {
                _elementSymbols.Add(b);
                decl.BaseType = DeclRef(b, new List<TsType>(), ctx).Text;
                _declByKey.TryGetValue(b, out var bd);
                decl.Base = bd;
            }
            else if (DomNames.Types.TryGetValue(el.SuperclassName, out string? grp)) decl.BaseType = "global::RecursiveAI.OneWebRuntime." + grp + "." + el.SuperclassName;
        }
        foreach (var m in el.Members)
        {
            if (m.Static || m.Privacy != "public" || m.Name.StartsWith("_", StringComparison.Ordinal) || m.Name.StartsWith("#", StringComparison.Ordinal)) continue;
            if (s_lifecycle.Contains(m.Name) || m.Name.EndsWith("Callback", StringComparison.Ordinal)) continue;
            int before = _fallbackCount;
            if (m.Kind == "field")
            {
                var type = ParseTypeText(m.TypeText);
                var t = MapType(type, ctx, true);
                if (t.IsVoid || t.IsNullish) t = Fb("property of type void or null");
                AddMember(decl, new CsMember { Kind = CsMemberKind.Property, Name = Names.Pascal(m.Name), JsName = m.Name, Type = t, ReadOnly = m.ReadOnly, Doc = Names.DocSummary(m.Description), Attribute = m.Attribute, Fallback = _fallbackCount != before }, "member '" + m.Name + "' of " + decl.Name);
            }
            else
            {
                var ps = m.Parameters.Select(p => new Parameter { Name = p.Name, Type = ParseTypeText(p.TypeText), Optional = p.Optional, Rest = p.Rest }).ToList();
                var cm = BuildMethod(decl, m.Name, new List<TypeParameter>(), ps, m.ReturnTypeText == null ? new KeywordType { Name = "void" } : ParseTypeText(m.ReturnTypeText), ctx, m.Description, null);
                if (cm != null) AddMember(decl, cm, "member '" + m.Name + "' of " + decl.Name);
            }
        }
        foreach (var a in el.Attributes)
        {
            if (a.FieldName != null && decl.Members.Any(m => m.JsName == a.FieldName)) continue;
            int before = _fallbackCount;
            var t = MapType(ParseTypeText(a.TypeText), ctx, true);
            AddMember(decl, new CsMember { Kind = CsMemberKind.Property, Name = Names.Pascal(a.FieldName ?? a.Name), JsName = a.FieldName ?? a.Name, Type = t, Attribute = a.Name, Doc = Names.DocSummary(a.Description), Fallback = _fallbackCount != before }, "attribute '" + a.Name + "' of " + decl.Name);
        }
        foreach (var s in el.Slots) decl.Slots.Add(new KeyValuePair<string, string?>(s.Name, s.Description));
        foreach (var s in el.CssParts) decl.Parts.Add(new KeyValuePair<string, string?>(s.Name, s.Description));
        foreach (var s in el.CssProperties) decl.CssProperties.Add(new KeyValuePair<string, string?>(s.Name, s.Description));
        foreach (var ev in el.Events) AddEvent(decl, ev.Name, ev.Description, ev.TypeText, ctx);
        _result.Stats.Elements++;
        _result.Diagnostics.Add(new MapDiagnostic { Id = "OWR008", Message = "element <" + el.TagName + "> (" + el.ClassName + ") has no declaration class; its members come from the manifest" });
    }

    private static TsType? ParseTypeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return Parser.ParseTypeText(text!);
    }

    /// <summary>Adds a typed C# event for a DOM event an element dispatches. The argument type comes from the global event maps, then the manifest's type text, then the platform Event.</summary>
    private void AddEvent(CsDecl decl, string eventName, string? description, string? typeText, TypeCtx ctx)
    {
        int before = _fallbackCount;
        CsT args;
        if (_eventMap.TryGetValue(eventName, out var mapped))
            args = MapType(mapped.Key, ctx.With(mapped.Value));
        else if (typeText != null && ParseTypeText(typeText) is TsType parsed)
            args = MapType(parsed, ctx);
        else
            args = CsT.Of("global::RecursiveAI.OneWebRuntime.Dom.Event");
        if (args.Text == JsValueText || args.IsVoid)
        {
            // An event whose declared type cannot be a class stays an Event; the platform type is always sound.
            args = CsT.Of("global::RecursiveAI.OneWebRuntime.Dom.Event");
            _fallbackCount = before;
        }
        string name = Names.EventName(eventName);
        if (decl.Members.Any(m => m.Name == name)) name += "Event";
        if (decl.Members.Any(m => m.Name == name && m.Kind == CsMemberKind.Event)) return;
        var ev = new CsMember { Kind = CsMemberKind.Event, Name = name, JsName = eventName, EventArgsType = args.Text, Type = args, Doc = Names.DocSummary(description), Fallback = args.Fallback };
        AddMember(decl, ev, "event '" + eventName + "' of " + decl.Name);
    }
}
