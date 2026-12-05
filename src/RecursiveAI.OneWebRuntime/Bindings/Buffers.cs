using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>
/// Buffer sources between script and C# (Web IDL 3.2.x "ArrayBuffer", "ArrayBufferView", "BufferSource"). C# sees the bytes as a
/// <see cref="Memory{T}"/> of <see cref="byte"/>: an argument is a copy of the bytes the view or buffer covers at the moment of the call, a result
/// becomes a new <c>ArrayBuffer</c> (or <c>Uint8Array</c> for a view type) holding the bytes.
/// </summary>
/// <remarks>
/// Workaround: the script engine exposes no host access to the bytes of an <c>ArrayBuffer</c> yet, so the copy goes through two small helper
/// functions per realm that move the bytes as a Latin-1 string. A host API for typed memory would make this a plain copy or an alias.
/// </remarks>
internal static class Buffers
{
    private const string HelperSource = """
        (function () {
          const isView = ArrayBuffer.isView, AB = ArrayBuffer, U8 = Uint8Array, fromCode = String.fromCharCode;
          const SAB = typeof SharedArrayBuffer === 'function' ? SharedArrayBuffer : null;
          const isBuffer = v => v instanceof AB || (SAB !== null && v instanceof SAB);
          return [
            v => isView(v) || isBuffer(v),
            v => {
              const bytes = isView(v) ? new U8(v.buffer, v.byteOffset, v.byteLength) : isBuffer(v) ? new U8(v) : null;
              if (bytes === null) { return undefined; }
              let s = '';
              for (let i = 0; i < bytes.length; i += 8192) { s += fromCode.apply(null, bytes.subarray(i, Math.min(i + 8192, bytes.length))); }
              return s;
            },
            (s, view) => {
              const u = new U8(s.length);
              for (let i = 0; i < s.length; i++) { u[i] = s.charCodeAt(i); }
              return view ? u : u.buffer;
            },
            (v, s) => {
              const u = isView(v) ? new U8(v.buffer, v.byteOffset, v.byteLength) : new U8(v);
              for (let i = 0; i < u.length; i++) { u[i] = s.charCodeAt(i); }
            },
          ];
        })()
        """;

    private static JsValue[] HelpersOf(WebRealm realm)
    {
        if (realm.BufferHelpers is { } existing)
        {
            return existing;
        }
        var list = realm.Js.Evaluate(HelperSource, "buffer helpers");
        var helpers = new JsValue[4];
        for (int i = 0; i < 4; i++)
        {
            helpers[i] = realm.Js.Get(list.AsObject!, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        realm.BufferHelpers = helpers;
        return helpers;
    }

    /// <summary>Whether the value is an <c>ArrayBuffer</c>, <c>SharedArrayBuffer</c> or a view over one.</summary>
    public static bool IsBufferSource(WebRealm realm, JsValue v) =>
        v.IsObject && realm.Js.Call(HelpersOf(realm)[0], JsValue.Undefined, v) is { IsBoolean: true, AsBoolean: true };

    /// <summary>The bytes of a buffer source value (a copy), or false when the value is not an <c>ArrayBuffer</c>, <c>SharedArrayBuffer</c> or view.</summary>
    public static bool TryBytes(WebRealm realm, JsValue v, out byte[] bytes)
    {
        var text = v.IsObject ? realm.Js.Call(HelpersOf(realm)[1], JsValue.Undefined, v) : JsValue.Undefined;
        if (!text.IsString)
        {
            bytes = [];
            return false;
        }
        string s = text.AsString;
        bytes = new byte[s.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)s[i];
        }
        return true;
    }

    /// <summary>Converts a buffer source argument to its bytes (a copy).</summary>
    /// <exception cref="JsException">The value is not a buffer source: a <c>TypeError</c> naming the member and argument.</exception>
    public static Memory<byte> ToBytes(in Arg a, JsValue v)
    {
        var realm = a.Realm;
        var text = v.IsObject ? realm.Js.Call(HelpersOf(realm)[1], JsValue.Undefined, v) : JsValue.Undefined;
        if (!text.IsString)
        {
            throw a.Fail("an ArrayBuffer or ArrayBufferView", v);
        }
        string s = text.AsString;
        var bytes = new byte[s.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)s[i];
        }
        return bytes;
    }

    /// <summary>
    /// Converts a <c>Uint8Array</c> argument that the operation may write into (Web IDL 3.2.26: a view the callee changes, such as
    /// <c>TextEncoder.encodeInto</c>'s destination): the bytes are a copy, written back to the script view when the member returns.
    /// </summary>
    public static Memory<byte> ToWritableBytes(in Arg a, JsValue v)
    {
        Memory<byte> bytes = ToBytes(a, v);
        (a.Realm.WriteBacks ??= []).Add((v, bytes));
        return bytes;
    }

    /// <summary>Writes the pending copies back into their script views (see <see cref="ToWritableBytes"/>).</summary>
    public static void FlushWriteBacks(WebRealm realm)
    {
        var pending = realm.WriteBacks;
        if (pending is null)
        {
            return;
        }

        realm.WriteBacks = null;
        foreach (var (target, bytes) in pending)
        {
            var span = bytes.Span;
            var chars = new char[span.Length];
            for (int i = 0; i < chars.Length; i++)
            {
                chars[i] = (char)span[i];
            }

            realm.Js.Call(HelpersOf(realm)[3], JsValue.Undefined, target, JsValue.FromString(new string(chars)));
        }
    }

    /// <summary>Converts bytes to a new <c>ArrayBuffer</c> (or, when <paramref name="view"/> is set, a <c>Uint8Array</c>).</summary>
    public static JsValue FromBytes(WebRealm realm, ReadOnlyMemory<byte> bytes, bool view)
    {
        var span = bytes.Span;
        var chars = new char[span.Length];
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = (char)span[i];
        }
        return realm.Js.Call(HelpersOf(realm)[2], JsValue.Undefined, JsValue.FromString(new string(chars)), JsValue.FromBoolean(view));
    }
}
