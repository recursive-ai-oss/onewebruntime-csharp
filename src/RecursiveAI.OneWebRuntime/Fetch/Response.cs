using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Streams;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>Behaviour of <c>Response</c> (Fetch Standard §5.5) and the Body mixin on it.</summary>
public partial class Response
{
    private FetchResponseData _data = new();
    private Headers _headers = null!;

    private Response(FetchResponseData data, HeadersGuard guard)
        : this(default(InheritanceToken))
    {
        _data = data;
        _headers = new Headers(data.Headers, guard);
    }

    /// <summary>Wraps what the fetch algorithm produced; its headers are immutable, as a fetched response's are.</summary>
    internal static Response FromData(FetchResponseData data) => new(data, HeadersGuard.Immutable);

    /// <summary>The response data.</summary>
    internal FetchResponseData Data => _data;

    // Fetch §5.5 "constructor": initialize a response with the init, then set the body.
    private partial void Construct(object? body, ResponseInit? init)
    {
        _data = new FetchResponseData { Type = ResponseType.Default };
        _headers = new Headers(_data.Headers, HeadersGuard.Response);
        FetchBody? extracted = null;
        string? contentType = null;
        if (body is not null)
        {
            extracted = FetchBody.Extract(body, out contentType);
        }

        Initialize(init ?? new ResponseInit(), extracted, contentType);
    }

    // Fetch "initialize a response" (§5.5).
    private void Initialize(ResponseInit init, FetchBody? body, string? contentType)
    {
        if (init.Status is < 200 or > 599)
        {
            throw new WebApiException(WebErrorKind.RangeError, "Failed to construct 'Response': The status provided (" + init.Status + ") is outside the range [200, 599].");
        }

        if (!HeaderRules.IsReasonPhrase(init.StatusText))
        {
            throw new WebApiException(WebErrorKind.TypeError, "Failed to construct 'Response': Invalid statusText");
        }

        _data.Status = init.Status;
        _data.StatusText = init.StatusText;
        if (init.Headers is { } headers)
        {
            Headers.Fill(_headers, headers);
        }

        if (body is not null)
        {
            if (HeaderRules.IsNullBodyStatus(init.Status))
            {
                throw new WebApiException(WebErrorKind.TypeError, "Failed to construct 'Response': Response with null body status cannot have body");
            }

            _data.Body = body;
            if (contentType is not null && !_data.Headers.Contains("content-type"))
            {
                _headers.Append("Content-Type", contentType);
            }
        }
    }

    /// <summary>The type: <c>basic</c>, <c>cors</c>, <c>default</c>, <c>error</c>, <c>opaque</c> or <c>opaqueredirect</c> (<c>type</c>).</summary>
    public virtual partial ResponseType Type => _data.Type;

    /// <summary>The last URL of the response's URL list without its fragment; empty for a response that was not fetched (<c>url</c>).</summary>
    public virtual partial string Url => _data.UrlList.Count == 0 ? "" : _data.UrlList[^1].Serialize(excludeFragment: true);

    /// <summary>Whether the request was redirected: the URL list has more than one entry (<c>redirected</c>).</summary>
    public virtual partial bool Redirected => _data.UrlList.Count > 1;

    /// <summary>The status code; 0 for an error, opaque and opaque-redirect response (<c>status</c>).</summary>
    public virtual partial ushort Status => (ushort)_data.Status;

    /// <summary>True when the status is 200 to 299 (<c>ok</c>).</summary>
    public virtual partial bool Ok => _data.Status is >= 200 and <= 299;

    /// <summary>The status message (<c>statusText</c>).</summary>
    public virtual partial string StatusText => _data.StatusText;

    /// <summary>The headers; immutable for a fetched response (<c>headers</c>).</summary>
    public virtual partial Headers Headers => _headers;

    /// <summary>The body as a stream, or null (<c>body</c>).</summary>
    public virtual partial ReadableStream? Body => _data.Body?.Stream;

    /// <summary>Whether the body has been read or is being read (<c>bodyUsed</c>).</summary>
    public virtual partial bool BodyUsed => _data.Body?.IsDisturbed ?? false;

    /// <summary>A network error response: status 0, type <c>error</c>, immutable headers, no body (<c>Response.error()</c>).</summary>
    public static partial Response Error() => new(FetchResponseData.NetworkError(""), HeadersGuard.Immutable);

    /// <summary>A redirect response to <paramref name="url"/> resolved against the document's URL (<c>Response.redirect()</c>).</summary>
    /// <exception cref="WebApiException">A <c>TypeError</c> when the URL does not parse; a <c>RangeError</c> for a status other than 301, 302, 303, 307 or 308.</exception>
    public static partial Response Redirect(string url, ushort status)
    {
        WebContext context = WebContext.Current;
        UrlRecord? baseUrl = context.BaseUrl is null ? null : UrlParser.Parse(context.BaseUrl.AbsoluteUri, null);
        UrlRecord? parsed = UrlParser.Parse(url, baseUrl);
        if (parsed is null)
        {
            throw new WebApiException(WebErrorKind.TypeError, "Failed to execute 'redirect' on 'Response': Cannot parse URL: " + (url.Length > 200 ? url[..200] : url));
        }

        if (!HeaderRules.IsRedirectStatus(status))
        {
            throw new WebApiException(WebErrorKind.RangeError, "Failed to execute 'redirect' on 'Response': Invalid status code " + status);
        }

        FetchResponseData data = new() { Type = ResponseType.Default, Status = status };
        data.Headers.Append("Location", parsed.Serialize());
        return new Response(data, HeadersGuard.Immutable);
    }

    /// <summary>A response whose body is the JSON text of <paramref name="data"/> and whose <c>Content-Type</c> is <c>application/json</c> (<c>Response.json()</c>).</summary>
    /// <exception cref="WebApiException">A <c>TypeError</c> when the value has no JSON form.</exception>
    public static partial Response Json(object? data, ResponseInit? init)
    {
        byte[] bytes = JsonValueCodec.Serialize(data);
        Response response = new(new FetchResponseData { Type = ResponseType.Default }, HeadersGuard.Response);
        response.Initialize(init ?? new ResponseInit(), new FetchBody(bytes), "application/json");
        return response;
    }

    /// <summary>A copy with a cloned body (<c>clone()</c>); a <c>TypeError</c> when the body is unusable.</summary>
    public virtual partial Response Clone()
    {
        if (_data.Body is { IsUnusable: true })
        {
            throw new WebApiException(WebErrorKind.TypeError, "Failed to execute 'clone' on 'Response': Response body is already used");
        }

        FetchResponseData copy = _data.Copy();
        copy.Body = _data.Body?.Clone();
        return new Response(copy, _headers.Guard);
    }

    /// <summary>Reads the body as an ArrayBuffer (<c>arrayBuffer()</c>).</summary>
    public virtual partial Task<Memory<byte>> ArrayBuffer() => BodyConsumers.ArrayBufferAsync(_data.Body);

    /// <summary>Reads the body as a Blob whose type is the response's <c>Content-Type</c> (<c>blob()</c>).</summary>
    public virtual partial Task<Blob> Blob() => BodyConsumers.BlobAsync(_data.Body, _data.Headers);

    /// <summary>Reads the body as bytes (<c>bytes()</c>).</summary>
    public virtual partial Task<Memory<byte>> Bytes() => BodyConsumers.ArrayBufferAsync(_data.Body);

    /// <summary>Parses the body as form data according to its <c>Content-Type</c> (<c>formData()</c>).</summary>
    public virtual partial Task<FormData> FormData() => BodyConsumers.FormDataAsync(_data.Body, _data.Headers);

    /// <summary>Parses the body as JSON into null, bool, double, string, <c>List&lt;object?&gt;</c> or <c>Dictionary&lt;string, object?&gt;</c> (<c>json()</c>).</summary>
    public virtual partial Task<object?> Json() => BodyConsumers.JsonAsync(_data.Body);

    /// <summary>Reads the body as UTF-8 text (<c>text()</c>).</summary>
    public virtual partial Task<string> Text() => BodyConsumers.TextAsync(_data.Body);
}
