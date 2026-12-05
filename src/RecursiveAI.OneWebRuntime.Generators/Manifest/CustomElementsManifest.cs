using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Generators.Json;

namespace RecursiveAI.OneWebRuntime.Generators.Manifest;

/// <summary>A named, documented entry such as a slot, CSS part, CSS custom property or CSS state.</summary>
internal sealed class CemNamed
{
    public string Name = "";
    public string? Description;
    public string? TypeText;
}

/// <summary>A parameter of a method in the manifest.</summary>
internal sealed class CemParameter
{
    public string Name = "";
    public string? TypeText;
    public bool Optional;
    public bool Rest;
}

/// <summary>A field or method of a custom element class.</summary>
internal sealed class CemMember
{
    public string Kind = "";
    public string Name = "";
    public string? TypeText;
    public string? Description;
    public bool Static;
    public bool ReadOnly;
    public string Privacy = "public";
    public string? Attribute;
    public string? Default;
    public bool Deprecated;
    public List<CemParameter> Parameters = new List<CemParameter>();
    public string? ReturnTypeText;
}

/// <summary>An attribute of a custom element and the field it reflects.</summary>
internal sealed class CemAttribute
{
    public string Name = "";
    public string? FieldName;
    public string? TypeText;
    public string? Default;
    public string? Description;
}

/// <summary>An event a custom element dispatches.</summary>
internal sealed class CemEvent
{
    public string Name = "";
    public string? TypeText;
    public string? Description;
}

/// <summary>One custom element (or element base class) from a manifest.</summary>
internal sealed class CemElement
{
    public string ClassName = "";
    public string? TagName;
    public string ModulePath = "";
    public string? Description;
    public string? Summary;
    public string? SuperclassName;
    public string? SuperclassModule;
    public bool IsCustomElement;
    public bool Deprecated;
    public List<CemAttribute> Attributes = new List<CemAttribute>();
    public List<CemMember> Members = new List<CemMember>();
    public List<CemEvent> Events = new List<CemEvent>();
    public List<CemNamed> Slots = new List<CemNamed>();
    public List<CemNamed> CssParts = new List<CemNamed>();
    public List<CemNamed> CssProperties = new List<CemNamed>();
    public List<CemNamed> CssStates = new List<CemNamed>();
}

/// <summary>A parsed custom-elements.json (the custom-elements-manifest schema, version 1.x).</summary>
internal sealed class CustomElementsManifest
{
    public string SchemaVersion = "";
    public int ModuleCount;
    public List<CemElement> Elements = new List<CemElement>();

    /// <summary>Reads a manifest. Entries the schema allows but the generator does not use (functions, variables, mixins) are skipped.</summary>
    /// <returns>null with <paramref name="error"/> set when the text is not a manifest.</returns>
    public static CustomElementsManifest? Read(string text, out string? error)
    {
        var root = JsonReader.Parse(text, out error);
        if (root == null) return null;
        if (!root.IsObject || !root["modules"].IsArray) { error = "not a custom elements manifest: no \"modules\" array"; return null; }
        var m = new CustomElementsManifest { SchemaVersion = root["schemaVersion"].AsString ?? "" };
        var tagByClass = new Dictionary<string, string>(StringComparer.Ordinal);
        // custom-element-definition exports name the tag even when the class declaration does not.
        foreach (var mod in root["modules"].AsArray)
        {
            m.ModuleCount++;
            foreach (var ex in mod["exports"].AsArray)
            {
                if (ex["kind"].AsString == "custom-element-definition" && ex["name"].AsString is string tag && ex["declaration"]["name"].AsString is string cls)
                    tagByClass[cls] = tag;
            }
        }
        foreach (var mod in root["modules"].AsArray)
        {
            string path = mod["path"].AsString ?? "";
            foreach (var decl in mod["declarations"].AsArray)
            {
                if (decl["kind"].AsString != "class") continue;
                bool ce = decl["customElement"].IsTrue || decl["tagName"].IsString;
                string name = decl["name"].AsString ?? "";
                if (!ce && !tagByClass.ContainsKey(name)) continue;
                var el = new CemElement
                {
                    ClassName = name,
                    ModulePath = path,
                    TagName = decl["tagName"].AsString,
                    Description = decl["description"].AsString,
                    Summary = decl["summary"].AsString,
                    SuperclassName = decl["superclass"]["name"].AsString,
                    SuperclassModule = decl["superclass"]["module"].AsString,
                    IsCustomElement = true,
                    Deprecated = decl["deprecated"].IsTrue || decl["deprecated"].IsString,
                };
                if (el.TagName == null && tagByClass.TryGetValue(name, out string? t)) el.TagName = t;
                foreach (var a in decl["attributes"].AsArray)
                    el.Attributes.Add(new CemAttribute { Name = a["name"].AsString ?? "", FieldName = a["fieldName"].AsString, TypeText = a["type"]["text"].AsString, Default = a["default"].AsString, Description = a["description"].AsString });
                foreach (var mem in decl["members"].AsArray)
                {
                    string kind = mem["kind"].AsString ?? "";
                    if (kind != "field" && kind != "method") continue;
                    var cm = new CemMember
                    {
                        Kind = kind,
                        Name = mem["name"].AsString ?? "",
                        TypeText = mem["type"]["text"].AsString,
                        Description = mem["description"].AsString,
                        Static = mem["static"].IsTrue,
                        ReadOnly = mem["readonly"].IsTrue,
                        Privacy = mem["privacy"].AsString ?? "public",
                        Attribute = mem["attribute"].AsString,
                        Default = mem["default"].AsString,
                        Deprecated = mem["deprecated"].IsTrue || mem["deprecated"].IsString,
                        ReturnTypeText = mem["return"]["type"]["text"].AsString,
                    };
                    foreach (var p in mem["parameters"].AsArray)
                        cm.Parameters.Add(new CemParameter { Name = p["name"].AsString ?? "", TypeText = p["type"]["text"].AsString, Optional = p["optional"].IsTrue || p["default"].IsString, Rest = p["rest"].IsTrue });
                    el.Members.Add(cm);
                }
                foreach (var ev in decl["events"].AsArray)
                    el.Events.Add(new CemEvent { Name = ev["name"].AsString ?? "", TypeText = ev["type"]["text"].AsString ?? ev["eventName"].AsString, Description = ev["description"].AsString });
                ReadNamed(decl["slots"], el.Slots);
                ReadNamed(decl["cssParts"], el.CssParts);
                ReadNamed(decl["cssProperties"], el.CssProperties);
                ReadNamed(decl["cssStates"], el.CssStates);
                m.Elements.Add(el);
            }
        }
        error = null;
        return m;
    }

    private static void ReadNamed(JsonValue array, List<CemNamed> into)
    {
        foreach (var v in array.AsArray)
            into.Add(new CemNamed { Name = v["name"].AsString ?? "", Description = v["description"].AsString, TypeText = v["type"]["text"].AsString });
    }

    /// <summary>Elements that carry a tag name (the ones a page can create from markup).</summary>
    public int TaggedCount
    {
        get
        {
            int n = 0;
            foreach (var e in Elements) if (e.TagName != null) n++;
            return n;
        }
    }
}
