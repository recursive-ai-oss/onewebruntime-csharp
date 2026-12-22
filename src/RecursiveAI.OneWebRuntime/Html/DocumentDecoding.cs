using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Encodings;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The character decoding of a document's bytes (HTML §13.2.3.2 "determining the character encoding", XML 1.0 appendix F): what a
/// navigation, a frame and the headless host share, so that <c>document.characterSet</c> says what the text was read as.
/// </summary>
internal static class DocumentDecoding
{
    // HTML lets a user agent choose how far the <meta> prescan reads. The bytes are all here, so a declaration that follows a long
    // comment or inline script is still found, without parsing the document twice.
    private const int PrescanLimit = 64 * 1024;

    internal readonly record struct Result(string Text, string Encoding);

    /// <summary>Decodes <paramref name="bytes"/> for a document of <paramref name="essence"/> served with <paramref name="contentType"/>.</summary>
    /// <param name="bytes">The whole response body.</param>
    /// <param name="contentType">The <c>Content-Type</c> header value, or null.</param>
    /// <param name="essence">The lower-case <c>type/subtype</c> the document is loaded as.</param>
    internal static Result Decode(ReadOnlyMemory<byte> bytes, string? contentType, string essence)
    {
        WhatwgEncoding? given = null;
        if (essence.EndsWith("/json", StringComparison.Ordinal) || essence.EndsWith("+json", StringComparison.Ordinal))
        {
            given = EncodingSniffer.ExtractFromContentType(contentType) ?? WhatwgEncoding.Utf8;
        }
        else if (essence is "text/xml" or "application/xml" or "application/xhtml+xml" or "image/svg+xml")
        {
            given = EncodingSniffer.ExtractFromContentType(contentType) ?? XmlDeclared(bytes.Span) ?? WhatwgEncoding.Utf8;
        }
        else if (essence != "text/html")
        {
            // Text documents have no <meta> to scan.
            given = EncodingSniffer.ExtractFromContentType(contentType) ?? WhatwgEncoding.Windows1252;
        }

        SourceText text = given is null
            ? SourceText.Decode(bytes, new DecodeOptions { ContentType = contentType, PrescanLimit = PrescanLimit })
            : SourceText.Decode(bytes, given, EncodingConfidence.Certain);
        return new Result(text.Text, text.Encoding.Name);
    }

    /// <summary>The text of a resource that is not a document: byte order mark, the response's charset, then <paramref name="fallback"/>.</summary>
    internal static string DecodeText(ReadOnlyMemory<byte> bytes, IReadOnlyList<KeyValuePair<string, string>> headers, string? fallback)
    {
        WhatwgEncoding encoding = EncodingSniffer.ExtractFromContentType(ContentTypeOf(headers))
            ?? (fallback is null ? null : WhatwgEncoding.ForLabel(fallback))
            ?? WhatwgEncoding.Utf8;
        return SourceText.Decode(bytes, encoding, EncodingConfidence.Certain).Text;
    }

    /// <summary>
    /// A style sheet (CSS Syntax 3 §3.2): byte order mark, the <c>charset</c> of <paramref name="contentType"/>, an <c>@charset</c> rule, then the
    /// <paramref name="environment"/> encoding of the document or sheet that refers to it, then UTF-8.
    /// </summary>
    internal static Result DecodeStyleSheet(ReadOnlyMemory<byte> bytes, string? contentType, string? environment)
    {
        WhatwgEncoding encoding = EncodingSniffer.ExtractFromContentType(contentType)
            ?? CharsetRule(bytes.Span)
            ?? (environment is null ? null : WhatwgEncoding.ForLabel(environment))
            ?? WhatwgEncoding.Utf8;
        SourceText text = SourceText.Decode(bytes, encoding, EncodingConfidence.Certain);
        return new Result(text.Text, text.Encoding.Name);
    }

    // Exactly @charset "label"; at the start, within 1024 bytes. A UTF-16 label in bytes that read as ASCII means UTF-8.
    private static WhatwgEncoding? CharsetRule(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> start = "@charset \""u8;
        if (!bytes.StartsWith(start))
        {
            return null;
        }

        ReadOnlySpan<byte> rest = bytes[start.Length..Math.Min(bytes.Length, 1024)];
        int end = rest.IndexOf((byte)'"');
        if (end < 0 || end + 1 >= rest.Length || rest[end + 1] != ';')
        {
            return null;
        }

        WhatwgEncoding? named = WhatwgEncoding.ForLabel(System.Text.Encoding.Latin1.GetString(rest[..end]));
        return named?.Name is "UTF-16BE" or "UTF-16LE" ? WhatwgEncoding.Utf8 : named;
    }

    /// <summary>The <c>Content-Type</c> header among <paramref name="headers"/> (the last one, as Fetch extracts it), or null.</summary>
    internal static string? ContentTypeOf(IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        string? value = null;
        foreach (KeyValuePair<string, string> h in headers)
        {
            if (string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                value = h.Value;
            }
        }

        return value;
    }

    // <?xml version="1.0" encoding="..."?> at the very start, in an ASCII-compatible encoding.
    private static WhatwgEncoding? XmlDeclared(ReadOnlySpan<byte> bytes)
    {
        if (!bytes.StartsWith("<?xml"u8))
        {
            return null;
        }

        int end = bytes[..Math.Min(bytes.Length, 256)].IndexOf("?>"u8);
        if (end < 0)
        {
            return null;
        }

        string declaration = System.Text.Encoding.Latin1.GetString(bytes[..end]);
        int at = declaration.IndexOf("encoding", StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        ReadOnlySpan<char> rest = declaration.AsSpan(at + "encoding".Length).TrimStart();
        if (rest.Length < 2 || rest[0] != '=')
        {
            return null;
        }

        rest = rest[1..].TrimStart();
        if (rest.Length < 2 || rest[0] is not ('"' or '\''))
        {
            return null;
        }

        int close = rest[1..].IndexOf(rest[0]);
        WhatwgEncoding? declared = close < 0 ? null : WhatwgEncoding.ForLabel(rest.Slice(1, close));
        // A declaration that could be read as bytes is not UTF-16, whatever it says.
        return declared is { IsUtf16: true } ? WhatwgEncoding.Utf8 : declared;
    }
}
