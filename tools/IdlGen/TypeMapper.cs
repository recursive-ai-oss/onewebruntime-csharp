using System;
using System.Collections.Generic;
using System.Linq;

namespace RecursiveAI.OneWebRuntime.IdlGen;

/// <summary>
/// Maps IDL types to the C# type text of the public surface (<c>docs/naming.md</c>, "Types"). Typedefs are resolved through the model
/// so a typedef of a union becomes that union.
/// </summary>
internal sealed class TypeMapper
{
    private static readonly Dictionary<string, string> s_primitives = new(StringComparer.Ordinal)
    {
        ["undefined"] = "void",
        ["boolean"] = "bool",
        ["byte"] = "sbyte",
        ["octet"] = "byte",
        ["short"] = "short",
        ["unsigned short"] = "ushort",
        ["long"] = "int",
        ["unsigned long"] = "uint",
        ["long long"] = "long",
        ["unsigned long long"] = "ulong",
        ["float"] = "float",
        ["unrestricted float"] = "float",
        ["double"] = "double",
        ["unrestricted double"] = "double",
        ["bigint"] = "System.Numerics.BigInteger",
        ["DOMString"] = "string",
        ["USVString"] = "string",
        ["ByteString"] = "string",
        ["CSSOMString"] = "string",
        ["WindowProxy"] = "Window",
        ["any"] = "object?",
        ["object"] = "object",
        ["symbol"] = "object",
        // Buffer sources become spans of their element type; the bindings decide whether the memory is shared or copied.
        ["ArrayBuffer"] = "System.Memory<byte>",
        ["SharedArrayBuffer"] = "System.Memory<byte>",
        ["ArrayBufferView"] = "System.Memory<byte>",
        ["DataView"] = "System.Memory<byte>",
        ["BufferSource"] = "System.Memory<byte>",
        ["AllowSharedBufferSource"] = "System.Memory<byte>",
        ["Int8Array"] = "System.Memory<sbyte>",
        ["Uint8Array"] = "System.Memory<byte>",
        ["Uint8ClampedArray"] = "System.Memory<byte>",
        ["Int16Array"] = "System.Memory<short>",
        ["Uint16Array"] = "System.Memory<ushort>",
        ["Int32Array"] = "System.Memory<int>",
        ["Uint32Array"] = "System.Memory<uint>",
        ["BigInt64Array"] = "System.Memory<long>",
        ["BigUint64Array"] = "System.Memory<ulong>",
        ["Float16Array"] = "System.Memory<System.Half>",
        ["Float32Array"] = "System.Memory<float>",
        ["Float64Array"] = "System.Memory<double>",
    };

    private readonly IdlModel? _model;

    /// <summary>Creates a mapper. With a model, typedefs resolve; without one every non-built-in name maps to itself.</summary>
    public TypeMapper(IdlModel? model = null) => _model = model;

    /// <summary>Qualifies the name of a generated type for use from the current file (empty-handed when the mapper has no emitter behind it).</summary>
    public Func<string, string>? Qualify { get; set; }

    /// <summary>
    /// Members of unions that are left out: Trusted Types (<c>(TrustedHTML or DOMString)</c>: the union is the string type, since Trusted Types enforcement
    /// is not part of this library's app tier and the string conversion of the bindings applies), <c>MediaSource</c> (<c>URL.createObjectURL</c>
    /// takes a <c>Blob</c> until media sources are generated; the member reappears with the media group), the GPU-backed canvas contexts and <c>VideoFrame</c> (<c>getContext</c> and the image sources list only the contexts and sources that exist; the members reappear with the graphics and media groups).
    /// </summary>
    public static bool IsSkippedUnionMember(string name) => name is "TrustedHTML" or "TrustedScript" or "TrustedScriptURL" or "MediaSource" or "TrustedHTMLParserOptions" or "WebGLRenderingContext" or "WebGL2RenderingContext" or "GPUCanvasContext" or "VideoFrame" or "ServiceWorker";

    /// <summary>Whether <paramref name="name"/> is an IDL built-in type with a fixed C# mapping.</summary>
    public static bool IsBuiltin(string name) => s_primitives.ContainsKey(name);

    /// <summary>The C# text for <paramref name="type"/>. <c>undefined</c> maps to <c>void</c>; the caller turns a <c>void</c> promise result into <c>Task</c>.</summary>
    public string Map(IdlType type)
    {
        if (_model is not null)
        {
            type = _model.ResolveTypedefs(type);
        }
        string core = MapCore(type, out bool alreadyNullable);
        return type.Nullable && !alreadyNullable ? core + "?" : core;
    }

    private string MapCore(IdlType type, out bool alreadyNullable)
    {
        alreadyNullable = false;
        switch (type.Kind)
        {
            case IdlTypeKind.Named:
                if (s_primitives.TryGetValue(type.Name, out var p))
                {
                    alreadyNullable = p.EndsWith('?');
                    return p == "Window" && Qualify is not null ? Qualify(p) : p;
                }
                return Qualify is not null ? Qualify(Naming.TypeName(type.Name)) : Naming.TypeName(type.Name);

            case IdlTypeKind.Generic:
                return type.Name switch
                {
                    "sequence" or "FrozenArray" => "System.Collections.Generic.IReadOnlyList<" + Map(type.Arguments[0]) + ">",
                    "ObservableArray" => "System.Collections.Generic.IList<" + Map(type.Arguments[0]) + ">",
                    "record" => "System.Collections.Generic.IReadOnlyDictionary<" + Map(type.Arguments[0]) + ", " + Map(type.Arguments[1]) + ">",
                    "async_sequence" => "System.Collections.Generic.IAsyncEnumerable<" + Map(type.Arguments[0]) + ">",
                    "Promise" => PromiseOf(type.Arguments[0]),
                    _ => throw new InvalidOperationException("unknown generic type " + type.Name),
                };

            default:
                return MapUnion(type, out alreadyNullable);
        }
    }

    /// <summary>The C# types of the flattened members of a union type, in order (after typedef resolution, nested unions merged, equal C# types collapsed).</summary>
    public IReadOnlyList<string> UnionMemberTypes(IdlType union)
    {
        bool nullable = false;
        var members = new List<string>();
        Flatten(_model is null ? union : _model.ResolveTypedefs(union), members, ref nullable);
        return members;
    }

    private string PromiseOf(IdlType result)
    {
        string inner = Map(result);
        return inner == "void" ? "System.Threading.Tasks.Task" : "System.Threading.Tasks.Task<" + inner + ">";
    }

    // Web IDL §2.13.16 "Union types": the member types are flattened (nested unions merge up, a nullable member makes the whole union
    // nullable), then types that map to the same C# type collapse (DOMString and USVString are both string). One left is that type.
    private string MapUnion(IdlType union, out bool alreadyNullable)
    {
        alreadyNullable = false;
        bool nullable = false;
        var members = new List<string>();
        Flatten(union, members, ref nullable);
        if (members.Count == 1)
        {
            string only = members[0];
            if (nullable && !only.EndsWith('?'))
            {
                only += "?";
            }
            alreadyNullable = nullable;
            return only;
        }
        alreadyNullable = false;
        if (members.Count > 8)
        {
            // Unions are generated up to 8 members; a wider one is passed as object and checked by the bindings.
            alreadyNullable = nullable;
            return nullable ? "object?" : "object";
        }
        string text = "RecursiveAI.OneWebRuntime.Union<" + string.Join(", ", members) + ">";
        if (nullable)
        {
            alreadyNullable = true;
            text += "?";
        }
        return text;
    }

    private void Flatten(IdlType union, List<string> members, ref bool nullable)
    {
        nullable |= union.Nullable;
        foreach (var raw in union.Arguments)
        {
            var m = _model is null ? raw : _model.ResolveTypedefs(raw);
            if (m.Kind == IdlTypeKind.Union)
            {
                Flatten(m, members, ref nullable);
                continue;
            }
            nullable |= m.Nullable;
            if (m.Kind == IdlTypeKind.Named && IsSkippedUnionMember(m.Name))
            {
                continue;
            }
            string text = Map(m with { Nullable = false });
            if (text == "void")
            {
                // 'undefined' in a union is the absent value: the union is nullable.
                nullable = true;
                continue;
            }
            if (text == "object?")
            {
                // 'any' inside a union already admits null.
                nullable = true;
                text = "object";
            }
            if (!members.Contains(text))
            {
                members.Add(text);
            }
        }
    }
}
