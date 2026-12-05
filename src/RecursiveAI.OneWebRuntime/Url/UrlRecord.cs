using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Url;

/// <summary>A URL record (URL Standard §4.1). A host is stored serialized; see <see cref="HostParser"/>.</summary>
internal sealed class UrlRecord
{
    /// <summary>The scheme, lower case, without the colon.</summary>
    internal string Scheme { get; set; } = "";

    /// <summary>The username, percent-encoded.</summary>
    internal string Username { get; set; } = "";

    /// <summary>The password, percent-encoded.</summary>
    internal string Password { get; set; } = "";

    /// <summary>The serialized host, or null when the URL has no host.</summary>
    internal string? Host { get; set; }

    /// <summary>The port, or null for none (including the scheme's default).</summary>
    internal int? Port { get; set; }

    /// <summary>The path segments, when the path is not opaque.</summary>
    internal List<string> Path { get; set; } = [];

    /// <summary>The opaque path, or null when the path is a list of segments.</summary>
    internal string? OpaquePath { get; set; }

    /// <summary>The query without the question mark, or null.</summary>
    internal string? Query { get; set; }

    /// <summary>The fragment without the number sign, or null.</summary>
    internal string? Fragment { get; set; }

    /// <summary>Whether the path is opaque (§4.1: "has an opaque path").</summary>
    internal bool HasOpaquePath => OpaquePath is not null;

    internal bool IsSpecial => UrlSchemes.IsSpecial(Scheme);

    internal bool IncludesCredentials => Username.Length > 0 || Password.Length > 0;

    internal bool CannotHaveUsernamePasswordPort => Host is null or "" || Scheme == "file";

    internal UrlRecord Clone() => new()
    {
        Scheme = Scheme,
        Username = Username,
        Password = Password,
        Host = Host,
        Port = Port,
        Path = [.. Path],
        OpaquePath = OpaquePath,
        Query = Query,
        Fragment = Fragment,
    };

    /// <summary>The URL path serializer (§4.4).</summary>
    internal string SerializePath()
    {
        if (OpaquePath is not null)
        {
            return OpaquePath;
        }

        StringBuilder sb = new();
        foreach (string segment in Path)
        {
            sb.Append('/').Append(segment);
        }

        return sb.ToString();
    }

    /// <summary>The URL serializer (§4.5).</summary>
    internal string Serialize(bool excludeFragment = false)
    {
        StringBuilder sb = new();
        sb.Append(Scheme).Append(':');
        if (Host is not null)
        {
            sb.Append("//");
            if (IncludesCredentials)
            {
                sb.Append(Username);
                if (Password.Length > 0)
                {
                    sb.Append(':').Append(Password);
                }

                sb.Append('@');
            }

            sb.Append(Host);
            if (Port is not null)
            {
                sb.Append(':').Append(Port.Value.ToString(CultureInfo.InvariantCulture));
            }
        }

        // §4.5 step 5: a null host with a path that starts with an empty segment would read as an authority.
        if (Host is null && OpaquePath is null && Path.Count > 1 && Path[0].Length == 0)
        {
            sb.Append("/.");
        }

        sb.Append(SerializePath());
        if (Query is not null)
        {
            sb.Append('?').Append(Query);
        }

        if (!excludeFragment && Fragment is not null)
        {
            sb.Append('#').Append(Fragment);
        }

        return sb.ToString();
    }

    /// <summary>The URL origin (§4.6) in the "serialization of an origin" form; "null" for an opaque origin.</summary>
    internal string SerializeOrigin()
    {
        switch (Scheme)
        {
            case "blob":
                {
                    if (OpaquePath is null)
                    {
                        return "null";
                    }

                    UrlRecord? inner = UrlParser.Parse(OpaquePath, null);
                    return inner is not null && inner.Scheme is "http" or "https" ? inner.SerializeOrigin() : "null";
                }

            case "ftp":
            case "http":
            case "https":
            case "ws":
            case "wss":
                return Scheme + "://" + Host + (Port is null ? "" : ":" + Port.Value.ToString(CultureInfo.InvariantCulture));
            default:
                return "null";
        }
    }

    /// <summary>The origin as a tuple, or null for an opaque origin.</summary>
    internal OriginTuple? GetOrigin()
    {
        string o = SerializeOrigin();
        if (o == "null")
        {
            return null;
        }

        string scheme = Scheme == "blob" ? UrlParser.Parse(OpaquePath!, null)!.Scheme : Scheme;
        UrlRecord src = Scheme == "blob" ? UrlParser.Parse(OpaquePath!, null)! : this;
        return new OriginTuple(scheme, src.Host ?? "", src.Port);
    }
}

/// <summary>A tuple origin (HTML §7.5): scheme, host and port, with the default port left null.</summary>
internal readonly record struct OriginTuple(string Scheme, string Host, int? Port)
{
    /// <summary>The effective port: the stated port or the scheme's default.</summary>
    internal int? EffectivePort => Port ?? UrlSchemes.DefaultPort(Scheme);
}

/// <summary>Special schemes and their default ports (§4.2).</summary>
internal static class UrlSchemes
{
    internal static bool IsSpecial(string scheme) => scheme is "ftp" or "file" or "http" or "https" or "ws" or "wss";

    internal static int? DefaultPort(string scheme) => scheme switch
    {
        "ftp" => 21,
        "http" or "ws" => 80,
        "https" or "wss" => 443,
        _ => null,
    };
}
