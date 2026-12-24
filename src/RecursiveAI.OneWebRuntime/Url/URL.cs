using System;

namespace RecursiveAI.OneWebRuntime.Url;

/// <summary>Behaviour of <c>URL</c> (URL Standard §6.1) over <see cref="UrlObject"/>.</summary>
public partial class URL
{
    private UrlObject _data = null!;
    private URLSearchParams? _searchParams;

    internal URL(UrlObject data)
        : this()
    {
        _data = data;
    }

    /// <summary>The URL record behind this object, for C# code that needs to parse or resolve without going through strings.</summary>
    internal UrlRecord Record => _data.Record;

    private partial void Construct(string url, string? @base) => _data = UrlObject.Create(url, @base);

    /// <summary>Parses <paramref name="input"/> against an optional base; null on failure, never throws (the internal fast path for C# callers).</summary>
    internal static UrlRecord? ParseRecord(string input, UrlRecord? baseUrl = null) => UrlParser.Parse(input, baseUrl);

    /// <inheritdoc cref="Href"/>
    public virtual partial string Href { get => _data.Href; set => _data.Href = value; }

    /// <summary>The URL's origin serialization (§6.1 <c>origin</c>); "null" for an opaque origin.</summary>
    public virtual partial string Origin => _data.Origin;

    /// <summary>The scheme and a colon.</summary>
    public virtual partial string Protocol { get => _data.Protocol; set => _data.Protocol = value; }

    /// <summary>The username, percent-encoded.</summary>
    public virtual partial string Username { get => _data.Username; set => _data.Username = value; }

    /// <summary>The password, percent-encoded.</summary>
    public virtual partial string Password { get => _data.Password; set => _data.Password = value; }

    /// <summary>The host and, when present, the port.</summary>
    public virtual partial string Host { get => _data.Host; set => _data.Host = value; }

    /// <summary>The host.</summary>
    public virtual partial string Hostname { get => _data.Hostname; set => _data.Hostname = value; }

    /// <summary>The port, or the empty string for none.</summary>
    public virtual partial string Port { get => _data.Port; set => _data.Port = value; }

    /// <summary>The path.</summary>
    public virtual partial string Pathname { get => _data.Pathname; set => _data.Pathname = value; }

    /// <summary>The query with its question mark, or the empty string.</summary>
    public virtual partial string Search
    {
        get => _data.Search;
        set => _data.Search = value;
    }

    /// <summary>The live <see cref="URLSearchParams"/> of this URL's query; the same object every time.</summary>
    public virtual partial URLSearchParams SearchParams => _searchParams ??= new URLSearchParams(_data.SearchParams);

    /// <summary>The fragment with its number sign, or the empty string.</summary>
    public virtual partial string Hash { get => _data.Hash; set => _data.Hash = value; }

    /// <summary>Parses a URL, returning null instead of throwing (<c>URL.parse</c>).</summary>
    public static partial URL? Parse(string url, string? @base)
    {
        UrlObject? o = UrlObject.TryCreate(url, @base);
        return o is null ? null : new URL(o);
    }

    /// <summary>Whether <paramref name="url"/> parses against the base (<c>URL.canParse</c>).</summary>
    public static partial bool CanParse(string url, string? @base) => UrlObject.CanParse(url, @base);

    /// <summary>The href, for JSON serialization.</summary>
    public virtual partial string ToJSON() => _data.ToJson();

    /// <summary>
    /// Creates a <c>blob:</c> URL for the blob in the current settings object's blob URL store (File API §8.3 <c>createObjectURL</c>); the URL
    /// stays valid until <see cref="RevokeObjectURL"/> or the end of the document.
    /// </summary>
    public static partial string CreateObjectURL(Union<Files.Blob, Media.MediaSource> obj) =>
        obj.Index == 1 ? WebContext.Current.BlobUrls.Create(obj.As1()) : WebContext.Current.BlobUrls.Create(obj.As2());

    /// <summary>Creates a <c>blob:</c> URL for a blob, as <see cref="CreateObjectURL(Union{Files.Blob, Media.MediaSource})"/> does.</summary>
    public static string CreateObjectURL(Files.Blob obj) => WebContext.Current.BlobUrls.Create(obj);

    /// <summary>Revokes a blob URL (File API §8.3 <c>revokeObjectURL</c>); an unknown URL is ignored.</summary>
    public static partial void RevokeObjectURL(string url) => WebContext.Current.BlobUrls.Revoke(url);
}
