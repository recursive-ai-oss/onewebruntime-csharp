using System;
using System.IO;
using System.Text;
using RecursiveAI.OneWebRuntime.Encoding;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Streams;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.AotSmoke;

/// <summary>URL parsing with IDNA, legacy-encoding decoding and a stream round trip: the paths that read embedded data files and use generics-heavy stream code.</summary>
internal static class WebApiSmoke
{
    /// <summary>Returns null when everything held, else what failed.</summary>
    internal static string? Run()
    {
        URL url = new("HTTPS://B\u00fccher.Example:443/a b/../c?q=\u00e9#f");
        if (url.Href != "https://xn--bcher-kva.example/c?q=%C3%A9#f")
        {
            return "url: " + url.Href;
        }

        URLSearchParams pairs = new(new Union<System.Collections.Generic.IReadOnlyList<System.Collections.Generic.IReadOnlyList<string>>, System.Collections.Generic.IReadOnlyDictionary<string, string>, string>("a=1&b=2&a=3"));
        if (pairs.GetAll("a").Count != 2)
        {
            return "search params";
        }

        string decoded = new TextDecoder("shift_jis").Decode(new byte[] { 0x82, 0xA0, 0x41 });
        if (decoded != "\u3042A")
        {
            return "shift_jis: " + decoded;
        }

        if (new TextDecoder("windows-1252").Decode(new byte[] { 0x80 }) != "\u20AC")
        {
            return "windows-1252";
        }

        ReadableStream text = new Blob([(object)System.Text.Encoding.UTF8.GetBytes("h\u00e9llo")]).TextStream();
        ReadableStreamDefaultReader reader = new(text);
        StringBuilder sb = new();
        while (true)
        {
            ReadableStreamReadResult r = reader.Read().GetAwaiter().GetResult();
            if (r.Done == true)
            {
                break;
            }

            sb.Append((string)r.Value!);
        }

        return sb.ToString() == "h\u00e9llo" ? null : "text stream: " + sb;
    }
}
