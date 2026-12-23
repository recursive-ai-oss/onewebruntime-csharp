using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Streams;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>
/// The Body mixin's consumers (Fetch §5.? "consume body") shared by <see cref="Request"/> and <see cref="Response"/>: read the body
/// completely, then package the bytes as the requested type. They reject with a <c>TypeError</c> when the body is unusable.
/// </summary>
internal static class BodyConsumers
{
    internal static async Task<byte[]> BytesAsync(FetchBody? body)
    {
        if (body is null)
        {
            return [];
        }

        return await WebContext.Current.OnLoop(body.ReadAllAsync()).ConfigureAwait(false);
    }

    internal static async Task<Memory<byte>> ArrayBufferAsync(FetchBody? body) => await WebContext.Current.OnLoop(BytesAsync(body)).ConfigureAwait(false);

    internal static async Task<string> TextAsync(FetchBody? body) => JsonValueCodec.DecodeUtf8(await WebContext.Current.OnLoop(BytesAsync(body)).ConfigureAwait(false));

    internal static async Task<object?> JsonAsync(FetchBody? body)
    {
        string text = await WebContext.Current.OnLoop(TextAsync(body)).ConfigureAwait(false);
        return JsonValueCodec.Parse(new System.Text.UTF8Encoding(false).GetBytes(text));
    }

    internal static async Task<Blob> BlobAsync(FetchBody? body, HeaderList headers)
    {
        byte[] bytes = await WebContext.Current.OnLoop(BytesAsync(body)).ConfigureAwait(false);
        string type = MimeType.Extract(headers)?.ToString() ?? "";
        return new Blob(new BlobBytes(bytes, 0, bytes.Length), Blob.NormalizeType(type));
    }

    internal static async Task<FormData> FormDataAsync(FetchBody? body, HeaderList headers)
    {
        MimeType? mime = MimeType.Extract(headers);
        byte[] bytes = await WebContext.Current.OnLoop(BytesAsync(body)).ConfigureAwait(false);
        if (mime is { Essence: "multipart/form-data" })
        {
            FormData? parsed = Multipart.Parse(bytes, mime.GetParameter("boundary") ?? "");
            return parsed ?? throw WebErrors.TypeError("Could not parse the body as multipart/form-data.");
        }

        if (mime is { Essence: "application/x-www-form-urlencoded" })
        {
            FormData form = new();
            foreach (KeyValuePair<string, string> pair in FormUrlEncoded.Parse(bytes))
            {
                form.Append(pair.Key, pair.Value);
            }

            return form;
        }

        throw WebErrors.TypeError("The body's Content-Type is not multipart/form-data or application/x-www-form-urlencoded.");
    }

    /// <summary>Makes <paramref name="dependent"/> abort when <paramref name="source"/> does (DOM "follow"), with the same reason.</summary>
    internal static void Follow(AbortSignal dependent, AbortSignal source)
    {
        if (source.Aborted)
        {
            dependent.SignalAbort(source.Reason);
            return;
        }

        source.AddAlgorithm(() => dependent.SignalAbort(source.Reason));
    }
}

/// <summary>Behaviour of <c>Request</c> (Fetch Standard §5.4) and the Body mixin on it.</summary>
public partial class Request
{
    private FetchRequestData _data = new();
    private Headers _headers = null!;
    private AbortSignal _signal = null!;

    private Request(FetchRequestData data, HeadersGuard guard, AbortSignal signal)
        : this()
    {
        _data = data;
        _headers = new Headers(data.Headers, guard);
        _signal = signal;
    }

    // The request a cache holds: a GET of the stored URL with the stored headers, immutable.
    internal static Request FromCache(string url, HeaderList headers) => new(
        new FetchRequestData { UrlList = [UrlParser.Parse(url, null)!], Headers = headers.Clone(), Mode = RequestMode.Cors, Origin = WebContext.Current.Origin },
        HeadersGuard.Immutable, AbortSignal.New(DomHost.Current));

    /// <summary>The request data the fetch algorithm works on.</summary>
    internal FetchRequestData Data => _data;

    // Fetch §5.4 "constructor": step numbers follow the specification's.
    private partial void Construct(Union<Request, string> input, RequestInit? init)
    {
        init ??= new RequestInit();
        WebContext context = WebContext.Current;
        FetchRequestData request;
        AbortSignal? inputSignal = null;
        if (input.Is2)
        {
            // Step 5: a string is parsed against the API base URL; failure or credentials are a TypeError.
            string text = input.As2();
            UrlRecord? parsed = UrlParser.Parse(text, BaseRecord(context));
            if (parsed is null)
            {
                throw WebErrors.TypeError("Failed to construct 'Request': Failed to parse URL from " + Shorten(text));
            }

            if (parsed.IncludesCredentials)
            {
                throw WebErrors.TypeError("Failed to construct 'Request': Request cannot be constructed from a URL that includes credentials: " + Shorten(text));
            }

            request = new FetchRequestData { UrlList = [parsed], Mode = RequestMode.Cors, Origin = context.Origin };
        }
        else
        {
            Request other = input.As1();
            request = other._data.Copy();
            inputSignal = other._signal;
        }

        // Step 12 (window must be null).
        if (init.Window is not null)
        {
            throw WebErrors.TypeError("Failed to construct 'Request': The window member must be null.");
        }

        // Step 15-17: referrer.
        if (init.Referrer is { } referrer)
        {
            if (referrer.Length == 0)
            {
                request.Referrer = "no-referrer";
            }
            else
            {
                UrlRecord? referrerUrl = UrlParser.Parse(referrer, BaseRecord(context));
                if (referrerUrl is null)
                {
                    throw WebErrors.TypeError("Failed to construct 'Request': Invalid referrer URL " + Shorten(referrer));
                }

                if (referrerUrl.Scheme == "about" && referrerUrl.OpaquePath == "client")
                {
                    request.Referrer = "client";
                }
                else if (referrerUrl.SerializeOrigin() != context.Origin)
                {
                    throw WebErrors.TypeError("Failed to construct 'Request': The referrer origin must match the document's origin.");
                }
                else
                {
                    request.Referrer = referrerUrl.Serialize();
                }
            }
        }

        if (init.ReferrerPolicy is { } policy)
        {
            request.ReferrerPolicy = Referrers.Token(RecursiveAI.OneWebRuntime.ReferrerPolicy.ReferrerPolicyExtensions.ToIdlString(policy)) ?? string.Empty;
        }

        // Steps 21-26: mode, credentials, cache, redirect, integrity, keepalive.
        if (init.Mode is { } mode)
        {
            if (mode == RequestMode.Navigate)
            {
                throw WebErrors.TypeError("Failed to construct 'Request': Cannot construct a Request with a RequestInit whose mode member is set as 'navigate'.");
            }

            request.Mode = mode;
        }

        if (init.Credentials is { } credentials)
        {
            request.Credentials = credentials;
        }

        if (init.Cache is { } cache)
        {
            request.Cache = cache;
        }

        if (request.Cache == RequestCache.OnlyIfCached && request.Mode != RequestMode.SameOrigin)
        {
            throw WebErrors.TypeError("Failed to construct 'Request': 'only-if-cached' can be set only with 'same-origin' mode.");
        }

        if (init.Redirect is { } redirect)
        {
            request.Redirect = redirect;
        }

        if (init.Integrity is { } integrity)
        {
            request.Integrity = integrity;
        }

        if (init.Keepalive is { } keepalive)
        {
            request.Keepalive = keepalive;
        }

        // Step 28: method.
        if (init.Method is { } method)
        {
            if (!HeaderRules.IsToken(method))
            {
                throw WebErrors.TypeError("Failed to construct 'Request': '" + Shorten(method) + "' is not a valid HTTP method.");
            }

            if (HeaderRules.IsForbiddenMethod(method))
            {
                throw WebErrors.TypeError("Failed to construct 'Request': '" + method + "' HTTP method is unsupported.");
            }

            request.Method = HeaderRules.NormalizeMethod(method);
        }

        // Step 29-30: signal.
        AbortSignal? followed = init.Signal ?? inputSignal;
        _signal = AbortSignal.New(DomHost.Current);
        if (followed is not null)
        {
            BodyConsumers.Follow(_signal, followed);
        }

        // Step 32-33: headers, with the guard of the mode.
        _data = request;
        HeadersGuard guard = request.Mode == RequestMode.NoCors ? HeadersGuard.RequestNoCors : HeadersGuard.Request;
        if (request.Mode == RequestMode.NoCors && !HeaderRules.IsCorsSafelistedMethod(request.Method))
        {
            throw WebErrors.TypeError("Failed to construct 'Request': '" + request.Method + "' is unsupported in no-cors mode.");
        }

        if (init.Headers is { } initHeaders)
        {
            request.Headers = new HeaderList();
            _headers = new Headers(request.Headers, guard);
            Headers.Fill(_headers, initHeaders);
        }
        else
        {
            _headers = new Headers(request.Headers, guard);
        }

        // Steps 34-37: body.
        FetchBody? inputBody = input.Is1 ? input.As1()._data.Body : null;
        if ((init.Body is not null || inputBody is not null) && request.Method is "GET" or "HEAD")
        {
            throw WebErrors.TypeError("Failed to construct 'Request': Request with GET/HEAD method cannot have body.");
        }

        FetchBody? initBody = null;
        string? contentType = null;
        if (init.Body is { } bodyInit)
        {
            initBody = FetchBody.Extract(bodyInit, out contentType, request.Keepalive);
        }

        FetchBody? finalBody = initBody;
        if (initBody is null && inputBody is not null)
        {
            if (inputBody.IsUnusable)
            {
                throw WebErrors.TypeError("Failed to construct 'Request': Cannot construct a Request with a Request object that has already been used.");
            }

            finalBody = inputBody.Transfer();
        }

        if (initBody is { Bytes: null })
        {
            if (init.Duplex is null)
            {
                throw WebErrors.TypeError("Failed to construct 'Request': The `duplex` member must be specified for a request with a streaming body.");
            }

            if (request.Mode is not (RequestMode.SameOrigin or RequestMode.Cors))
            {
                throw WebErrors.TypeError("Failed to construct 'Request': A request with a streaming body must have mode 'same-origin' or 'cors'.");
            }

            request.Duplex = RequestDuplex.Half;
        }

        if (initBody is not null && contentType is not null && !request.Headers.Contains("content-type"))
        {
            _headers.Append("Content-Type", contentType);
        }

        request.Body = finalBody;
    }

    private static UrlRecord? BaseRecord(WebContext context) => context.BaseUrl is null ? null : UrlParser.Parse(context.BaseUrl.AbsoluteUri, null);

    private static string Shorten(string s) => s.Length > 200 ? s[..200] + "..." : s;

    /// <summary>The method (<c>method</c>).</summary>
    public virtual partial string Method => _data.Method;

    /// <summary>The URL, serialized with its fragment (<c>url</c>).</summary>
    public virtual partial string Url => _data.Url.Serialize();

    /// <summary>The headers, guarded as a request's are (<c>headers</c>).</summary>
    public virtual partial Headers Headers => _headers;

    /// <summary>The destination; empty for a request made by script (<c>destination</c>).</summary>
    public virtual partial RequestDestination Destination => _data.Destination;

    /// <summary><c>""</c> for no referrer, <c>about:client</c> for the document's URL, else the URL (<c>referrer</c>).</summary>
    public virtual partial RecursiveAI.OneWebRuntime.ReferrerPolicy.ReferrerPolicy ReferrerPolicy =>
        RecursiveAI.OneWebRuntime.ReferrerPolicy.ReferrerPolicyExtensions.TryParse(_data.ReferrerPolicy, out var named) ? named : RecursiveAI.OneWebRuntime.ReferrerPolicy.ReferrerPolicy.Empty;

    /// <inheritdoc />
    public virtual partial string Referrer => _data.Referrer switch { "no-referrer" => "", "client" => "about:client", var url => url };

    /// <summary>The mode (<c>mode</c>).</summary>
    public virtual partial RequestMode Mode => _data.Mode;

    /// <summary>The credentials mode (<c>credentials</c>).</summary>
    public virtual partial RequestCredentials Credentials => _data.Credentials;

    /// <summary>The cache mode (<c>cache</c>).</summary>
    public virtual partial RequestCache Cache => _data.Cache;

    /// <summary>The redirect mode (<c>redirect</c>).</summary>
    public virtual partial RequestRedirect Redirect => _data.Redirect;

    /// <summary>The integrity metadata (<c>integrity</c>).</summary>
    public virtual partial string Integrity => _data.Integrity;

    /// <summary>The keepalive flag (<c>keepalive</c>).</summary>
    public virtual partial bool Keepalive => _data.Keepalive;

    /// <summary>Always false: a request made by script is not a reload navigation.</summary>
    public virtual partial bool IsReloadNavigation => false;

    /// <summary>Always false: a request made by script is not a history navigation.</summary>
    public virtual partial bool IsHistoryNavigation => false;

    /// <summary>The signal that aborts the request (<c>signal</c>).</summary>
    public virtual partial AbortSignal Signal => _signal;

    /// <summary>The duplex (<c>duplex</c>).</summary>
    public virtual partial RequestDuplex Duplex => RequestDuplex.Half;

    /// <summary>The body as a stream, or null for a request without one (<c>body</c>).</summary>
    public virtual partial ReadableStream? Body => _data.Body?.Stream;

    /// <summary>Whether the body has been read or is being read (<c>bodyUsed</c>).</summary>
    public virtual partial bool BodyUsed => _data.Body?.IsDisturbed ?? false;

    /// <summary>A copy of the request with a cloned body (<c>clone()</c>); a <c>TypeError</c> when the body is unusable.</summary>
    public virtual partial Request Clone()
    {
        if (_data.Body is { IsUnusable: true })
        {
            throw WebErrors.TypeError("Failed to execute 'clone' on 'Request': Request body is already used");
        }

        FetchRequestData copy = _data.Copy();
        copy.Body = _data.Body?.Clone();
        AbortSignal signal = AbortSignal.New(DomHost.Current);
        BodyConsumers.Follow(signal, _signal);
        return new Request(copy, _headers.Guard, signal);
    }

    /// <summary>Reads the body as an ArrayBuffer (<c>arrayBuffer()</c>).</summary>
    public virtual partial Task<Memory<byte>> ArrayBuffer() => BodyConsumers.ArrayBufferAsync(_data.Body);

    /// <summary>Reads the body as a Blob whose type is the request's <c>Content-Type</c> (<c>blob()</c>).</summary>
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
