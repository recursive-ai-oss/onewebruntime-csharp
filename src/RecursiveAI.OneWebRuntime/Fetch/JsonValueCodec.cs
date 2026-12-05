using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>
/// JSON text to and from the C# value model the platform uses for script values (<c>null</c>, <see cref="bool"/>, <see cref="double"/>,
/// <see cref="string"/>, <c>List&lt;object?&gt;</c> for arrays and <c>Dictionary&lt;string, object?&gt;</c> for objects), written over
/// <see cref="Utf8JsonReader"/> and <see cref="Utf8JsonWriter"/> without reflection. Used by <c>Body.json()</c>, <c>Response.json()</c>
/// and <c>XMLHttpRequest</c> with <c>responseType</c> <c>json</c>.
/// </summary>
internal static class JsonValueCodec
{
    /// <summary>The deepest nesting accepted; deeper input is a <c>SyntaxError</c> instead of a stack overflow.</summary>
    internal const int MaxDepth = 512;

    /// <summary>Parses UTF-8 JSON text (ECMA-262 <c>JSON.parse</c> grammar). A byte order mark is not allowed.</summary>
    /// <exception cref="Dom.DomException">A <c>SyntaxError</c> for invalid input, trailing content or nesting beyond <see cref="MaxDepth"/>.</exception>
    internal static object? Parse(ReadOnlySpan<byte> utf8)
    {
        try
        {
            Utf8JsonReader reader = new(utf8, new JsonReaderOptions { MaxDepth = MaxDepth, CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
            if (!reader.Read())
            {
                throw WebErrors.Dom("Unexpected end of JSON input", "SyntaxError");
            }

            object? value = ReadValue(ref reader);
            if (reader.Read())
            {
                throw WebErrors.Dom("Unexpected non-whitespace character after JSON", "SyntaxError");
            }

            return value;
        }
        catch (JsonException e)
        {
            throw WebErrors.Dom("Invalid JSON: " + e.Message, "SyntaxError");
        }
    }

    // JSON.parse (ECMA-262 §25.5.1) accepts an escaped lone surrogate ("\ud800"), which GetString rejects, so those strings are unescaped by hand.
    private static string ReadString(ref Utf8JsonReader reader)
    {
        try
        {
            return reader.GetString()!;
        }
        catch (InvalidOperationException)
        {
            return Unescape(reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan);
        }
    }

    private static string Unescape(ReadOnlySpan<byte> raw)
    {
        StringBuilder sb = new(raw.Length);
        int i = 0;
        while (i < raw.Length)
        {
            int start = i;
            while (i < raw.Length && raw[i] != (byte)'\\')
            {
                i++;
            }

            sb.Append(System.Text.Encoding.UTF8.GetString(raw[start..i]));
            if (i >= raw.Length)
            {
                break;
            }

            i++;
            byte c = raw[i++];
            switch (c)
            {
                case (byte)'b': sb.Append('\b'); break;
                case (byte)'f': sb.Append('\f'); break;
                case (byte)'n': sb.Append('\n'); break;
                case (byte)'r': sb.Append('\r'); break;
                case (byte)'t': sb.Append('\t'); break;
                case (byte)'u':
                    sb.Append((char)int.Parse(System.Text.Encoding.ASCII.GetString(raw.Slice(i, 4)), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default: sb.Append((char)c); break;
            }
        }

        return sb.ToString();
    }

    private static object? ReadValue(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;
            case JsonTokenType.True:
                return true;
            case JsonTokenType.False:
                return false;
            case JsonTokenType.String:
                return ReadString(ref reader);
            case JsonTokenType.Number:
                return double.Parse(System.Text.Encoding.UTF8.GetString(reader.ValueSpan), NumberStyles.Float, CultureInfo.InvariantCulture);
            case JsonTokenType.StartArray:
                {
                    List<object?> list = [];
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        list.Add(ReadValue(ref reader));
                    }

                    return list;
                }

            case JsonTokenType.StartObject:
                {
                    Dictionary<string, object?> map = new(StringComparer.Ordinal);
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                    {
                        string name = ReadString(ref reader);
                        reader.Read();
                        map[name] = ReadValue(ref reader);
                    }

                    return map;
                }

            default:
                throw WebErrors.Dom("Unexpected token in JSON", "SyntaxError");
        }
    }

    /// <summary>
    /// Serializes a value as <c>JSON.stringify</c> would: numbers as shortest round-trip, non-finite numbers as <c>null</c>, arrays and
    /// string-keyed dictionaries as JSON arrays and objects.
    /// </summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for a value outside the model, a cycle, or nesting beyond <see cref="MaxDepth"/>.</exception>
    internal static byte[] Serialize(object? value)
    {
        using System.IO.MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream, new JsonWriterOptions { Indented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, SkipValidation = true }))
        {
            Write(writer, value, 0);
        }

        return stream.ToArray();
    }

    private static void Write(Utf8JsonWriter writer, object? value, int depth)
    {
        if (depth > MaxDepth)
        {
            throw WebErrors.TypeError("Converting circular structure to JSON (or nested too deeply)");
        }

        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case bool b:
                writer.WriteBooleanValue(b);
                break;
            case string s:
                writer.WriteStringValue(Url.PercentEncoding.ScrubSurrogates(s));
                break;
            case double d:
                WriteNumber(writer, d);
                break;
            case float f:
                WriteNumber(writer, f);
                break;
            case int i:
                writer.WriteNumberValue(i);
                break;
            case long l:
                writer.WriteNumberValue((double)l);
                break;
            case uint u:
                writer.WriteNumberValue(u);
                break;
            case IReadOnlyDictionary<string, object?> map:
                writer.WriteStartObject();
                foreach (KeyValuePair<string, object?> entry in map)
                {
                    writer.WritePropertyName(Url.PercentEncoding.ScrubSurrogates(entry.Key));
                    Write(writer, entry.Value, depth + 1);
                }

                writer.WriteEndObject();
                break;
            case System.Collections.IEnumerable list when value is not IDictionary<string, object?>:
                writer.WriteStartArray();
                foreach (object? item in list)
                {
                    Write(writer, item, depth + 1);
                }

                writer.WriteEndArray();
                break;
            case IDictionary<string, object?> dictionary:
                writer.WriteStartObject();
                foreach (KeyValuePair<string, object?> entry in dictionary)
                {
                    writer.WritePropertyName(Url.PercentEncoding.ScrubSurrogates(entry.Key));
                    Write(writer, entry.Value, depth + 1);
                }

                writer.WriteEndObject();
                break;
            default:
                throw WebErrors.TypeError("The value of type " + value.GetType().Name + " cannot be converted to JSON");
        }
    }

    private static void WriteNumber(Utf8JsonWriter writer, double d)
    {
        if (double.IsFinite(d))
        {
            writer.WriteNumberValue(d);
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    /// <summary>The UTF-8 decode of bytes with a leading byte order mark removed (Encoding "UTF-8 decode").</summary>
    internal static string DecodeUtf8(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            bytes = bytes[3..];
        }

        return new UTF8Encoding(false, false).GetString(bytes);
    }
}
