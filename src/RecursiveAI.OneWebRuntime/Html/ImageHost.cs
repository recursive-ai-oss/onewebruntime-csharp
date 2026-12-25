using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The loading of <c>img</c> elements (HTML §4.8.4.3 "update the image data"): selecting the source from <c>src</c>, <c>srcset</c>,
/// <c>sizes</c> and <c>&lt;picture&gt;</c>, fetching it through the resolver, decoding it through the host's <see cref="IImageDecoder"/>,
/// the <c>load</c> and <c>error</c> events, the list of available images, <c>complete</c>, <c>decode()</c>, lazy loading, and delaying
/// the document's load event. Event-loop thread only. Made only when the host has a decoder.
/// </summary>
internal sealed class ImageHost : MutationHooks
{
    private enum RequestState
    {
        Unavailable,
        CompletelyAvailable,
        Broken,
    }

    private sealed class Request
    {
        public string Url = string.Empty;       // the serialized URL, shown as currentSrc
        public string Key = string.Empty;       // the same without the fragment, the key of the list of available images
        public RequestState State;
        public DecodedImage Image;
        public Picture? Picture;                // what this request's own response held, for a canvas to draw
        public string AvailableKey = string.Empty;
        public double Density = 1;
        public CancellationTokenSource? Cancel;
        public bool Delaying;
        public bool Settled;
        public int ExternalHeld;                // 1 while the loop is told an operation is in flight for this request
        public List<TaskCompletionSource>? Waiters;
    }

    /// <summary>
    /// What one response held: its encoded bytes, and whether it came from another origin without CORS, so that a canvas it is drawn on can
    /// no longer be read. The two belong together. Pixels for a canvas are decoded from these bytes and never taken from a store keyed by
    /// address, which can hold another response of the same address.
    /// </summary>
    internal sealed class Picture(byte[] bytes, bool opaque)
    {
        private ICanvasHost? _decodedBy;
        private WeakReference<ICanvasSurface>? _decoded;

        public bool Opaque { get; } = opaque;

        public int Length => bytes.Length;

        /// <summary>The pixels, which the caller only reads; null when the host cannot decode the bytes.</summary>
        public ICanvasSurface? Surface(ICanvasHost host)
        {
            if (_decodedBy == host && _decoded is not null && _decoded.TryGetTarget(out ICanvasSurface? held))
            {
                return held;
            }

            ICanvasSurface? made = host.DecodeImage(bytes);
            if (made is not null)
            {
                _decodedBy = host;
                _decoded = new WeakReference<ICanvasSurface>(made);
            }

            return made;
        }
    }

    private sealed class Entry(MutableNode node)
    {
        public MutableNode Node { get; } = node;
        public Request Current { get; set; } = new();
        public Request? Pending { get; set; }
        public int Version { get; set; }
        public bool Started { get; set; }
        public Request? LazyRequest { get; set; }
        public bool LazyRestart { get; set; }
        public bool Inert { get; set; }
    }

    private sealed class LazyStep(ImageHost owner) : IRenderingStep
    {
        public RenderingStepKind Kind => RenderingStepKind.IntersectionObservers;

        public void Run(double timestamp) => owner.RunLazySteps();
    }

    /// <summary>Largest response body accepted for an image, a bound on untrusted input.</summary>
    internal const int MaxBodyBytes = 64 * 1024 * 1024;

    // Chrome loads a lazy image once it is within this distance of the viewport (observed; the specification leaves the distance to the user agent).
    private const double LazyMargin = 1250;

    private const int MaxAvailable = 512;

    // The most encoded bytes the list of available images keeps for images no element may hold any more.
    private const long MaxAvailableBytes = 64 * 1024 * 1024;

    private readonly DomHost _host;
    private readonly IImageDecoder _decoder;
    private readonly Dictionary<ulong, Entry> _entries = [];
    private readonly Dictionary<string, (DecodedImage Image, double Density, Picture Picture)> _available = new(StringComparer.Ordinal);
    private long _availableBytes;
    private long _bytesSincePrune;

    // What canvases drew last, the latest at the end, so that drawing an image again does not decode it again. A Picture holds its pixels
    // weakly; this is all that holds them, and it is bounded: the latest whatever its size, and others while all come to no more than this.
    private const long MaxDrawnBytes = 64 * 1024 * 1024;
    private const int MaxDrawn = 256;
    private readonly List<ICanvasSurface> _drawn = [];
    private long _drawnBytes;
    private readonly List<Action> _idleCallbacks = [];
    private int _delays;
    private int _pruneAt = 1024;
    private bool _lazyStepAdded;
    private bool _mediaHooked;

    internal void Release()
    {
        if (_mediaHooked)
        {
            _host.Seams.Media.Changed -= OnEnvironmentChanged;
        }
    }

    internal ImageHost(DomHost host, IImageDecoder decoder)
    {
        _host = host;
        _decoder = decoder;
        host.Document.AddMutationHooks(this, "img");
        host.Document.AddMutationHooks(this, "source");
        // Images of a tree parsed before the loop existed start as if they had just been inserted.
        for (MutableNode n = host.Document.Root; !n.IsNull; n = DomHost.NextInTree(n, host.Document.Root))
        {
            if (IsImg(n) && n.IsConnected && (n.HasAttribute("src") || n.HasAttribute("srcset")))
            {
                Schedule(n, restart: true);
            }
        }
    }

    /// <summary>How many requests currently delay the document's load event.</summary>
    internal int Delays => _delays;

    /// <summary>Runs <paramref name="callback"/> once no image delays the load event any more (on the loop, after the last event was dispatched).</summary>
    internal void WhenNoDelays(Action callback) => _idleCallbacks.Add(callback);

    private HtmlEventLoop? Loop => _host.Loop;

    // The document must have a browsing context ("fully active"); documents made by createHTMLDocument and the like never load images.
    private bool FullyActive => _host.DefaultView is not null && Loop is not null;

    // ---- hooks ----

    public override void PostConnectionSteps(MutableNode connected)
    {
        if (IsImg(connected) && (!_entries.TryGetValue(connected.Key, out Entry? e) || !e.Started))
        {
            Schedule(connected, restart: true);
        }
        else if (IsImg(connected) && InPicture(connected))
        {
            Schedule(connected, restart: false);
        }
    }

    public override void RemovingSteps(MutableNode removed, MutableNode oldParent)
    {
        // HTML §4.8.4.3: an img whose parent was a picture selects again (it no longer has that picture's sources).
        if (IsImg(removed) && IsPicture(oldParent))
        {
            Schedule(removed, restart: false);
        }
        else if (removed.LocalName == "source" && removed.Namespace == ElementNamespace.Html && IsPicture(oldParent))
        {
            // A source removed from a picture: the images of that picture select again.
            for (MutableNode n = oldParent.FirstChild; !n.IsNull; n = n.NextSibling)
            {
                if (IsImg(n) && _entries.TryGetValue(n.Key, out Entry? e) && e.Started)
                {
                    Schedule(n, restart: false);
                }
            }
        }
    }

    public override void CloningSteps(MutableNode copy, MutableNode source, bool subtree)
    {
        if (IsImg(copy) && (copy.HasAttribute("src") || copy.HasAttribute("srcset")))
        {
            Schedule(copy, restart: true);
        }
    }

    public override void AttributeChangeSteps(MutableNode element, string localName, AttributeNamespace ns, string? oldValue, string? value)
    {
        if (ns != AttributeNamespace.None)
        {
            return;
        }

        if (IsImg(element))
        {
            switch (localName)
            {
                case "src":
                case "srcset":
                case "sizes":
                    Schedule(element, restart: true);
                    break;
                case "crossorigin":
                    // HTML §2.5.4 CORS settings attributes: only a change of state (none, anonymous, use credentials) is a relevant mutation.
                    if (CorsState(oldValue) != CorsState(value))
                    {
                        Schedule(element, restart: true);
                    }

                    break;
                case "loading" when !string.Equals(value, "lazy", StringComparison.OrdinalIgnoreCase):
                    // HTML §4.8.4.3: a lazy image whose loading attribute changes to eager starts at once.
                    if (_entries.TryGetValue(element.Key, out Entry? e) && e.LazyRequest is not null)
                    {
                        ResumeLazy(e);
                    }

                    break;
            }
        }
        else if (element.LocalName == "source" && element.Parent is { IsNull: false } parent && IsPicture(parent)
            && localName is "srcset" or "sizes" or "media" or "type")
        {
            // HTML §4.8.4.3: a change to a source of a picture updates the images after it.
            for (MutableNode n = parent.FirstChild; !n.IsNull; n = n.NextSibling)
            {
                if (IsImg(n))
                {
                    Schedule(n, restart: false);
                }
            }
        }
    }

    // HTML §4.8.4.3: adoption is a relevant mutation, so an image a script adopts into the page loads although it is not inserted.
    public override void AdoptingSteps(MutableNode node, MutableDocument oldDocument)
    {
        if (IsImg(node) && (node.HasAttribute("src") || node.HasAttribute("srcset")))
        {
            Schedule(node, restart: true);
        }
    }

    public override void InsertionSteps(MutableNode inserted)
    {
        if (IsImg(inserted) && _entries.TryGetValue(inserted.Key, out Entry? held) && held.Inert && _host.Loads(inserted))
        {
            Schedule(inserted, restart: true);
        }

        // A source inserted into a picture, or an img inserted into one, selects again for the images of that picture.
        if (inserted.LocalName == "source" && inserted.Namespace == ElementNamespace.Html && inserted.Parent is { IsNull: false } parent && IsPicture(parent))
        {
            for (MutableNode n = parent.FirstChild; !n.IsNull; n = n.NextSibling)
            {
                if (IsImg(n) && _entries.TryGetValue(n.Key, out Entry? e) && e.Started)
                {
                    Schedule(n, restart: false);
                }
            }
        }
    }

    private static int CorsState(string? value) =>
        value is null ? 0 : string.Equals(value, "use-credentials", StringComparison.OrdinalIgnoreCase) ? 2 : 1;

    private static bool IsImg(MutableNode n) => n.Namespace == ElementNamespace.Html && n.LocalName == "img";

    private static bool IsPicture(MutableNode n) => !n.IsNull && n.Namespace == ElementNamespace.Html && n.LocalName == "picture";

    private static bool InPicture(MutableNode img) => img.Parent is { IsNull: false } p && IsPicture(p);

    // ---- queries for the element ----

    // The element is about to be released.
    internal void Forget(ulong key) => _entries.Remove(key);

    internal ImageState Query(MutableNode node)
    {
        bool hasSrc = node.HasAttribute("src"), hasSrcset = node.HasAttribute("srcset");
        _entries.TryGetValue(node.Key, out Entry? e);
        Request cur = e?.Current ?? new Request();
        // HTML §4.8.3 "complete".
        bool complete = (!hasSrc && !hasSrcset)
            || (!hasSrcset && (node.GetAttribute("src") ?? string.Empty).Length == 0)
            || (e?.Pending is null && cur.State is RequestState.CompletelyAvailable or RequestState.Broken);
        if (e is null && (hasSrc || hasSrcset) && !(hasSrc && !hasSrcset && (node.GetAttribute("src") ?? string.Empty).Length == 0))
        {
            complete = false;
        }

        uint w = 0, h = 0;
        if (cur.State == RequestState.CompletelyAvailable)
        {
            double d = cur.Density > 0 ? cur.Density : 1;
            w = (uint)Math.Round(cur.Image.Width / d, MidpointRounding.AwayFromZero);
            h = (uint)Math.Round(cur.Image.Height / d, MidpointRounding.AwayFromZero);
        }

        return new ImageState(complete, w, h, cur.State == RequestState.Unavailable && cur.Url.Length == 0 ? string.Empty : cur.Url);
    }

    /// <summary>The image of the element when it is loaded: its decoded size is known to the layout through the decoder.</summary>
    internal bool IsLoaded(MutableNode node) => _entries.TryGetValue(node.Key, out Entry? e) && e.Current.State == RequestState.CompletelyAvailable;

    /// <summary><c>decode()</c> (HTML §4.8.4.3): settles once the image is decoded, or rejects with <c>EncodingError</c>.</summary>
    internal Task Decode(MutableNode node, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (cancellationToken.IsCancellationRequested)
        {
            tcs.SetException(new OperationCanceledException(cancellationToken));
            return tcs.Task;
        }

        if (Loop is not { } loop || !FullyActive)
        {
            tcs.SetException(Encoding());
            return tcs.Task;
        }

        // The microtask lets an update queued by a src assignment just before decode() run first.
        loop.QueueMicrotask(() =>
        {
            if (!_entries.TryGetValue(node.Key, out Entry? e))
            {
                tcs.SetException(Encoding());
                return;
            }

            Request req = e.Pending ?? e.Current;
            if (req.State == RequestState.CompletelyAvailable && e.Pending is null)
            {
                tcs.SetResult();
            }
            else if (req.State == RequestState.Broken || (req.State == RequestState.Unavailable && req.Url.Length == 0 && e.LazyRequest is null))
            {
                tcs.SetException(Encoding());
            }
            else
            {
                (req.Waiters ??= []).Add(tcs);
            }
        });
        return tcs.Task;
    }

    private static Dom.DomException Encoding() => new("The source image cannot be decoded.", "EncodingError");

    // ---- update the image data ----

    private void Schedule(MutableNode img, bool restart)
    {
        if (Loop is not { } loop)
        {
            return;
        }

        if (!_entries.TryGetValue(img.Key, out Entry? e))
        {
            if (_entries.Count >= _pruneAt || _bytesSincePrune > MaxAvailableBytes)
            {
                Prune();
            }

            e = new Entry(img);
            _entries[img.Key] = e;
        }

        e.Started = true;
        int version = ++e.Version;
        // HTML §4.8.4.3 step 5: the selection runs in a microtask, after the script that set the attributes.
        loop.QueueMicrotask(() =>
        {
            if (e.Version == version && !img.IsStale)
            {
                UpdateTheImageData(e, restart);
            }
        });
    }

    private void Prune()
    {
        List<ulong>? stale = null;
        foreach ((ulong key, Entry e) in _entries)
        {
            if (e.Node.IsStale && e.Pending is null)
            {
                (stale ??= []).Add(key);
            }
        }

        if (stale is not null)
        {
            foreach (ulong key in stale)
            {
                _entries.Remove(key);
            }
        }

        _pruneAt = Math.Max(1024, _entries.Count * 2);
        _bytesSincePrune = 0;
    }

    private void UpdateTheImageData(Entry e, bool restart)
    {
        MutableNode img = e.Node;
        if (!FullyActive)
        {
            return;
        }

        // In template contents: the insertion that takes it out starts the load.
        e.Inert = !_host.Loads(img);
        if (e.Inert)
        {
            return;
        }

        // A choice among sources reads the viewport's size and pixel ratio; a lone src needs neither, and no layout.
        if (img.HasAttribute("srcset") || InPicture(img))
        {
            _host.Services.SyncMedia();
        }

        Uri? baseUrl = TryBase();
        string? selected = SelectSource(img, out double density);
        // WPT null-image-source expects no error for an empty srcset or a bare picture child, only for a src attribute or a non-empty srcset.
        bool mentioned = img.HasAttribute("src") || !string.IsNullOrWhiteSpace(img.GetAttribute("srcset"));
        Uri? resolved = null;
        if (selected is not null && baseUrl is not null)
        {
            resolved = ParseUrl(baseUrl, selected);
        }

        if (selected is null || resolved is null)
        {
            // Steps "selected source is null" and "failed to parse": the current request is broken and error fires (when the element asks for an image).
            CancelPending(e);
            CancelRequest(e.Current);
            e.LazyRequest = null;
            var broken = new Request { State = RequestState.Broken };
            broken.Url = string.Empty;
            e.Current = broken;
            Announce(e);
            if (mentioned)
            {
                QueueEvent(e, broken, "error", delaying: false);
            }

            return;
        }

        string url = resolved.AbsoluteUri;
        string key = resolved.GetLeftPart(UriPartial.Query);
        if (!restart && e.Pending is null && e.Current.Key == key && e.Current.State == RequestState.CompletelyAvailable)
        {
            e.Current.Density = density;
            Announce(e);
            return; // the environment changed but the choice did not
        }

        if (!restart && e.Pending is { } same && same.Key == key)
        {
            return;
        }

        // The list of available images: the element is at once completely available, and load fires from a task.
        // The list of available images is keyed by the CORS mode too (HTML): a no-cors copy does not satisfy a crossorigin image.
        string available = e.Node.GetAttribute("crossorigin") is { } mode ? mode.ToLowerInvariant() + "\n" + key : key;
        if (_available.TryGetValue(available, out var known))
        {
            CancelPending(e);
            CancelRequest(e.Current);
            e.LazyRequest = null;
            var ready = new Request { Url = url, Key = key, State = RequestState.CompletelyAvailable, Image = known.Image, Picture = known.Picture, Density = density };
            e.Current = ready;
            Announce(e);
            QueueEvent(e, ready, "load", delaying: false);
            return;
        }

        var request = new Request { Url = url, Key = key, AvailableKey = available, Density = density };
        CancelPending(e);
        if (e.Current.State is RequestState.Unavailable or RequestState.Broken)
        {
            CancelRequest(e.Current);
            e.Current = request;
        }
        else
        {
            e.Pending = request;
        }

        e.LazyRequest = null;
        if (IsLazy(img) && _host.Services.HasLayout)
        {
            // HTML §4.8.4.3 lazy loading: nothing is fetched, and the load event is not delayed, until the image is near the viewport.
            e.LazyRequest = request;
            e.LazyRestart = restart;
            // Until it is fetched the element shows nothing: layout must not load the src attribute on its own.
            if (e.Current.State != RequestState.CompletelyAvailable && _decoder is IImageElementSink sink)
            {
                sink.ImageChanged(e.Node, string.Empty, 1);
            }

            EnsureLazyStep();
            _host.Services.RequestFrame();
            return;
        }

        StartFetch(e, request, resolved);
    }

    private static bool IsLazy(MutableNode img) => string.Equals(img.GetAttribute("loading"), "lazy", StringComparison.OrdinalIgnoreCase);

    private Uri? TryBase()
    {
        try
        {
            return new Uri(_host.DocumentObject.BaseUrl, UriKind.Absolute);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    private Uri? ParseUrl(Uri baseUrl, string text)
    {
        try
        {
            // URL Standard basic URL parser, so a leading C0 control or a no-break space behaves as in a browser (System.Uri trims and escapes differently).
            Url.UrlRecord? baseRecord = Url.UrlParser.Parse(baseUrl.AbsoluteUri, null);
            Url.UrlRecord? record = baseRecord is null ? null : Url.UrlParser.Parse(text, baseRecord, _host.DocumentObject.UrlEncoding);
            return record is null ? null : new Uri(record.Serialize(), UriKind.Absolute);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    // HTML §4.8.4.3 "select an image source": the sources of the picture before the img, then the img's own srcset and src.
    private string? SelectSource(MutableNode img, out double density)
    {
        density = 1;
        MediaFeatures features = _host.Seams.Media.Features;
        bool Matches(string query) => MediaQueryList.Parse(query).Matches(features);
        if (InPicture(img))
        {
            for (MutableNode n = img.Parent.FirstChild; !n.IsNull && !n.Equals(img); n = n.NextSibling)
            {
                if (n.Namespace != ElementNamespace.Html || n.LocalName != "source")
                {
                    continue;
                }

                string? srcset = n.GetAttribute("srcset");
                if (string.IsNullOrWhiteSpace(srcset))
                {
                    continue;
                }

                if (n.GetAttribute("type") is { } type && !IsSupportedType(type))
                {
                    continue;
                }

                if (n.GetAttribute("media") is { } media && media.Trim().Length > 0 && !Matches(media))
                {
                    continue;
                }

                var candidates = ImageSourceSelection.ParseSrcset(srcset);
                double size = ImageSourceSelection.SourceSize(n.GetAttribute("sizes"), Matches, features.Width);
                if (ImageSourceSelection.Select(candidates, size, features.DevicePixelRatio, out ImageCandidate chosen, out density))
                {
                    return chosen.Url;
                }
            }
        }

        string? own = img.GetAttribute("srcset");
        string? src = img.GetAttribute("src");
        List<ImageCandidate> list = own is null ? [] : ImageSourceSelection.ParseSrcset(own);
        if (src is { Length: > 0 })
        {
            // The src attribute is the 1x candidate only when no candidate has that density and none has a width (HTML §4.8.4.3).
            bool anyWidth = false, has1x = false;
            foreach (ImageCandidate c in list)
            {
                anyWidth |= c.Width > 0;
                has1x |= c.Width == 0 && c.Density == 1;
            }

            if (!anyWidth && !has1x)
            {
                list.Add(new ImageCandidate(src, 0, 1));
            }
        }

        if (list.Count == 0)
        {
            if (src is { Length: > 0 })
            {
                return src;
            }

            return null;
        }

        double sourceSize = ImageSourceSelection.SourceSize(img.GetAttribute("sizes"), Matches, features.Width);
        if (!ImageSourceSelection.Select(list, sourceSize, features.DevicePixelRatio, out ImageCandidate pick, out density))
        {
            return src is { Length: > 0 } ? src : null;
        }

        return pick.Url;
    }

    // The image formats the library's decoders accept; a source naming another type is skipped (HTML §4.8.4.3 "type").
    private static bool IsSupportedType(string type)
    {
        string essence = type.Split(';')[0].Trim().ToLowerInvariant();
        if (essence.Length == 0)
        {
            return true; // an empty type filters nothing
        }

        return essence is "image/jpeg" or "image/jpg" or "image/pjpeg" or "image/png" or "image/apng" or "image/gif" or "image/webp"
            or "image/svg+xml" or "image/bmp" or "image/x-icon" or "image/vnd.microsoft.icon";
    }

    // ---- fetching ----

    private void StartFetch(Entry e, Request request, Uri uri)
    {
        HtmlEventLoop loop = Loop!;
        request.Cancel = new CancellationTokenSource();
        BeginDelay(request);
        CancellationToken token = request.Cancel.Token;
        string? cors = e.Node.GetAttribute("crossorigin");
        var resource = new ResourceRequest(new Uri(request.Key, UriKind.Absolute), ResourceKind.Image)
        {
            ReferrerPolicy = Fetch.Referrers.Token(e.Node.GetAttribute("referrerpolicy")),
            FromImageSet = e.Node.HasAttribute("srcset") || e.Node.Parent is { IsNull: false, LocalName: "picture" },
            Mode = cors is null ? "no-cors" : "cors",
            Credentials = cors is null || string.Equals(cors, "use-credentials", StringComparison.OrdinalIgnoreCase) ? "include" : "same-origin",
            InitiatorOrigin = _host.DocumentUrl is { } du ? WebContext.OriginOf(du) : null,
        };
        loop.BeginExternal();
        request.ExternalHeld = 1;
        // The load ends in events at the element, which may be in no tree and in no script's hands by then.
        Dom.Node held = _host.Wrap(e.Node)!;
        Task<(Uri Final, byte[]? Bytes, bool Opaque)> fetch = _host.Scripting?.PolicyRefuses(resource) == true
            ? Task.FromResult<(Uri, byte[]?, bool)>((resource.Url, null, false))
            : FetchAsync(ResolverFor(resource), resource, token);
        fetch.ContinueWith(
            (t, _) =>
            {
                try
                {
                    loop.QueueTask(TaskSource.Networking, () => Fetched(e, request, t));
                    GC.KeepAlive(held);
                }
                finally
                {
                    ReleaseExternal(request);
                }
            },
            null,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    // A blob URL is answered from the document's own store, and only for a document of the URL's origin (File API, "blob URL store"): the
    // bytes then count as the page's own, so another origin's must not be served here.
    private IResourceResolver ResolverFor(ResourceRequest request) =>
        request.Url.Scheme == "blob" && _host.Scripting is { } scripting && _host.DocumentUrl is { } document
        && Uri.TryCreate(request.Url.AbsoluteUri["blob:".Length..], UriKind.Absolute, out Uri? inner) && WebContext.OriginOf(inner) == WebContext.OriginOf(document)
            ? new Files.BlobUrlResolver(scripting.Environment.BlobUrls, _host.Seams.Resolver)
            : _host.Seams.Resolver;

    // A cancelled request no longer keeps the loop busy, whether or not the resolver ever answers.
    private void ReleaseExternal(Request request)
    {
        if (Interlocked.Exchange(ref request.ExternalHeld, 0) == 1)
        {
            Loop?.EndExternal();
        }
    }

    private static async Task<(Uri Final, byte[]? Bytes, bool Opaque)> FetchAsync(IResourceResolver resolver, ResourceRequest request, CancellationToken token)
    {
        if (request.Url.Scheme == "data")
        {
            // Fetch §4.2 scheme fetch, "data": the engine decodes it; the host never sees it.
            Url.UrlRecord? record = Url.UrlParser.Parse(request.Url.AbsoluteUri, null);
            Fetch.DataUrl.Result? result = record is null ? null : Fetch.DataUrl.Process(record);
            return (request.Url, result?.Body, false);
        }

        using ResourceResponse response = await resolver.FetchAsync(request, token).ConfigureAwait(false);
        if (response.Status is < 200 or > 299)
        {
            return (request.Url, null, false);
        }

        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        int read;
        while ((read = await response.Body.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return (request.Url, null, false);
            }

            buffer.Write(chunk, 0, read);
        }

        return (response.FinalUrl ?? request.Url, buffer.ToArray(), response.Opaque);
    }

    // The networking task of a finished fetch: HTML §4.8.4.3 "update the image data" step "wait for the fetch" through "queue an element task".
    /// <summary>True when the image the element shows came from another origin without CORS.</summary>
    internal bool IsOpaque(MutableNode element) => _entries.TryGetValue(element.Key, out Entry? e) && e.Current.Picture is { Opaque: true };

    /// <summary>The pixels of a picture of this document, held for a while so that the next draw finds them.</summary>
    internal ICanvasSurface? PixelsOf(Picture picture, ICanvasHost host)
    {
        ICanvasSurface? surface = picture.Surface(host);
        if (surface is null || (_drawn.Count > 0 && _drawn[^1] == surface))
        {
            return surface;
        }

        if (!_drawn.Remove(surface))
        {
            _drawnBytes += 4L * surface.Width * surface.Height;
        }

        _drawn.Add(surface);
        while (_drawn.Count > 1 && (_drawnBytes > MaxDrawnBytes || _drawn.Count > MaxDrawn))
        {
            _drawnBytes -= 4L * _drawn[0].Width * _drawn[0].Height;
            _drawn.RemoveAt(0);
        }

        return surface;
    }

    /// <summary>The picture of the element's current request and its pixel density, or null while it has none to draw.</summary>
    internal (Picture Picture, double Density)? PictureOf(MutableNode element) =>
        _entries.TryGetValue(element.Key, out Entry? e) && e.Current is { State: RequestState.CompletelyAvailable, Picture: { } picture } current
            ? (picture, current.Density > 0 ? current.Density : 1)
            : null;

    private void Fetched(Entry e, Request request, Task<(Uri Final, byte[]? Bytes, bool Opaque)> task)
    {
        if (request.Settled || (request != e.Current && request != e.Pending))
        {
            return; // replaced meanwhile: its delay was already ended
        }

        bool ok = false;
        if (task.IsCompletedSuccessfully && task.Result.Bytes is { } bytes && bytes.Length > 0)
        {
            try
            {
                // The decoder's reads are this document's.
                using IDisposable? current = _host.Scripting?.MakeCurrent();
                ok = _decoder.TryDecode(task.Result.Final, bytes, out DecodedImage image);
                if (ok)
                {
                    request.Image = image;
                    request.Picture = new Picture(bytes, task.Result.Opaque);
                    _bytesSincePrune += bytes.Length;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ok = false; // a decoder that throws on a hostile file has rejected it
            }
        }

        request.Settled = true;
        request.State = ok ? RequestState.CompletelyAvailable : RequestState.Broken;
        if (request == e.Pending)
        {
            e.Pending = null;
            e.Current = request;
        }

        if (ok)
        {
            if (_available.Count >= MaxAvailable || _availableBytes + request.Picture!.Length > MaxAvailableBytes)
            {
                _available.Clear();
                _availableBytes = 0;
            }

            _availableBytes += request.Picture!.Length;
            _available[request.AvailableKey] = (request.Image, request.Density, request.Picture);
        }

        if (request == e.Current)
        {
            Announce(e);
        }

        _host.Loop?.NoteWork();
        SettleWaiters(request, ok);
        QueueEvent(e, request, ok ? "load" : "error", delaying: true);
    }

    // Tells a decoder that follows elements (layout) which image the element now shows, once it is available.
    private void Announce(Entry e)
    {
        if (_decoder is IImageElementSink sink && !e.Node.IsStale)
        {
            bool available = e.Current.State == RequestState.CompletelyAvailable;
            sink.ImageChanged(e.Node, available ? e.Current.Url : null, available && e.Current.Density > 0 ? e.Current.Density : 1);
        }
    }

    private static void SettleWaiters(Request request, bool ok)
    {
        if (request.Waiters is not { } waiters)
        {
            return;
        }

        request.Waiters = null;
        foreach (TaskCompletionSource w in waiters)
        {
            if (ok)
            {
                w.TrySetResult();
            }
            else
            {
                w.TrySetException(Encoding());
            }
        }
    }

    // "Queue an element task on the DOM manipulation task source" that fires the event; the request stops delaying the load event after it.
    private void QueueEvent(Entry e, Request request, string type, bool delaying)
    {
        if (Loop is not { } loop)
        {
            return;
        }

        if (!delaying)
        {
            BeginDelay(request); // an available image still holds the load event until its event has fired
        }

        loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            try
            {
                if (!e.Node.IsStale)
                {
                    EventDispatcher.Dispatch(new EventTargetRef(e.Node), new DomEvent(type), _host.Document.EventHooks);
                }
            }
            finally
            {
                EndDelay(request);
            }
        });
    }

    // ---- aborting ----

    private void CancelPending(Entry e)
    {
        if (e.Pending is { } p)
        {
            e.Pending = null;
            CancelRequest(p);
        }
    }

    private void CancelRequest(Request r)
    {
        if (!r.Settled)
        {
            r.Settled = true;
            r.Cancel?.Cancel();
            ReleaseExternal(r);
            EndDelay(r);
            SettleWaiters(r, ok: false);
        }
    }

    /// <summary>Gives up every image still being fetched (HTML "abort a document").</summary>
    internal void Abort()
    {
        foreach (Entry e in new List<Entry>(_entries.Values))
        {
            CancelPending(e);
            if (e.Current.Delaying)
            {
                CancelRequest(e.Current);
            }
        }
    }

    // ---- delaying the load event ----

    private void BeginDelay(Request r)
    {
        if (!r.Delaying)
        {
            r.Delaying = true;
            _delays++;
        }
    }

    private void EndDelay(Request r)
    {
        if (!r.Delaying)
        {
            return;
        }

        r.Delaying = false;
        if (--_delays == 0 && _idleCallbacks.Count > 0)
        {
            Action[] callbacks = [.. _idleCallbacks];
            _idleCallbacks.Clear();
            foreach (Action cb in callbacks)
            {
                cb();
            }
        }
    }

    // ---- lazy loading and environment changes ----

    private void EnsureLazyStep()
    {
        if (!_lazyStepAdded && Loop is { } loop)
        {
            _lazyStepAdded = true;
            loop.AddRenderingStep(new LazyStep(this));
        }

        if (!_mediaHooked && !_host.IsUnshown)
        {
            _mediaHooked = true;
            _host.Seams.Media.Changed += OnEnvironmentChanged;
        }
    }

    private void RunLazySteps()
    {
        bool any = false;
        foreach (Entry e in _entries.Values)
        {
            any |= e.LazyRequest is not null;
        }

        if (!any || _host.Services.RenderingProvider is not { } layout)
        {
            return;
        }

        layout.UpdateStyleAndLayout();
        double vw = layout.ViewportWidth, vh = layout.ViewportHeight;
        List<Entry>? due = null;
        foreach (Entry e in _entries.Values)
        {
            if (e.LazyRequest is null || e.Node.IsStale || !e.Node.IsConnected)
            {
                continue;
            }

            LayoutRect r = layout.GetBoundingClientRect(e.Node);
            bool near = r.Right >= -LazyMargin && r.Bottom >= -LazyMargin && r.X <= vw + LazyMargin && r.Y <= vh + LazyMargin;
            if (near)
            {
                (due ??= []).Add(e);
            }
        }

        if (due is not null)
        {
            foreach (Entry e in due)
            {
                ResumeLazy(e);
            }
        }
    }

    private void ResumeLazy(Entry e)
    {
        Request? request = e.LazyRequest;
        e.LazyRequest = null;
        if (request is null)
        {
            return;
        }

        if (request.Settled || (request != e.Current && request != e.Pending))
        {
            return;
        }

        StartFetch(e, request, new Uri(request.Url));
    }

    // HTML §4.8.4.3: a change of viewport, pixel density or media features selects again; an unchanged choice does nothing.
    private void OnEnvironmentChanged()
    {
        List<MutableNode>? nodes = null;
        foreach (Entry e in _entries.Values)
        {
            if (!e.Node.IsStale && e.Started && (e.Node.HasAttribute("srcset") || InPicture(e.Node)))
            {
                (nodes ??= []).Add(e.Node);
            }
        }

        if (nodes is not null)
        {
            foreach (MutableNode n in nodes)
            {
                Schedule(n, restart: false);
            }
        }
    }
}
