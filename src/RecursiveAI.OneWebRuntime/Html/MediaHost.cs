using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Media;

namespace RecursiveAI.OneWebRuntime.Html;

// What one media element keeps beyond its IDL state once it has a resource or has been asked to play.
internal sealed class MediaState(MediaHost host, HTMLMediaElement element)
{
    public MediaHost Host { get; } = host;

    public HTMLMediaElement Element { get; } = element;

    public IMediaPlayer? Player;

    // True once the player has been given the current resource; until then Phase is the networkState.
    public bool Opened;
    public ushort Phase;
    public string CurrentSrc = string.Empty;

    // Counts loads, so work queued for an earlier one is dropped.
    public int Generation;

    public bool Deferred;
    public bool Exhausted;
    public bool PlayRequested;
    public bool CanAutoplay = true;
    public bool Silenced;
    public bool OriginClean = true;

    // The frame last handed to layout (-1 for none), and HTML's show poster flag.
    public long ShownFrame = -1;
    public bool ShowPoster = true;
    public long Bytes;
    public double PollUntil;

    // The position jumped since the cues were last looked at.
    public bool Sought;
    public MediaSource? Source;
    public List<TaskCompletionSource> Pending = [];
    public List<TaskCompletionSource> Aborted = [];
    public HashSet<ulong> TriedSources = [];
    public CancellationTokenSource? Fetch;
    public bool FetchCounted;
    private MediaError? _error;
    private double _time;
    private long _timeTask = -1;

    public ushort NetworkState => Opened && Player is { } p ? (ushort)p.NetworkState : Phase;

    public ushort ReadyState => Opened && Player is { } p ? (ushort)p.ReadyState : (ushort)0;

    public MediaError? Error
    {
        get
        {
            if (!Opened || Player is not { ErrorCode: > 0 } p)
            {
                return _error = null;
            }

            return _error ??= MediaError.Create((ushort)p.ErrorCode, p.ErrorMessage);
        }
    }

    // HTML "official playback position": the same answer for the whole of a task.
    public double CurrentTime
    {
        get
        {
            if (ReadyState == 0 || Player is null)
            {
                return Element.DefaultStartPosition;
            }

            long task = Host.TasksRun;
            if (task != _timeTask)
            {
                _timeTask = task;
                _time = Player.CurrentTime;
            }

            return _time;
        }
    }

    public void ForgetTime() => _timeTask = -1;

    // What a video element shows: its current frame, or null while there is none or its poster stands (HTML §4.8.9).
    public MediaFrame? Picture()
    {
        if (!Opened || Player is not { ReadyState: >= 2 } player)
        {
            return null;
        }

        ShowPoster &= player.Paused && !player.Seeking && player.CurrentTime <= 0;
        return !(ShowPoster && Element.HasAttribute("poster")) && player.TryGetFrame(out MediaFrame frame) ? frame : null;
    }

    public void Seek(double time, bool fast = false)
    {
        // Before metadata the element keeps the position; a media source player keeps it too, and applies it when the media arrives.
        if (Player is not { } player || !Opened || (player.ReadyState == 0 && Source is null))
        {
            return;
        }

        ForgetTime();
        Sought = true;
        if (fast)
        {
            player.FastSeek(time);
        }
        else
        {
            player.CurrentTime = time;
        }

        Host.Touch(this);
    }
}

// The media elements of one document (HTML §4.8.11): resource selection, fetching, autoplay, play promises, and the clock that keeps the
// host's players moving.
internal sealed class MediaHost : MutationHooks, IDisposable
{
    // Each open video keeps a handful of decoded frames, about 25 MB at 1080p, so this also bounds their memory.
    internal const int MaxPlayers = 32;
    internal const long MaxResourceBytes = 256L * 1024 * 1024;
    internal const long MaxDocumentBytes = 384L * 1024 * 1024;
    private const int MaxRedirects = 20;
    private const double PollMilliseconds = 16;
    private const double PollWindow = 5000;

    private readonly DomHost _host;
    private readonly List<MediaState> _players = [];
    private IScheduler? _scheduler;
    private IScheduledCallback? _timer;
    private bool _tickQueued;
    private bool _disposed;
    private long _bytes;

    internal MediaHost(DomHost host, IMediaPlayback playback)
    {
        _host = host;
        Playback = playback;
        host.Document.AddMutationHooks(this, "video");
        host.Document.AddMutationHooks(this, "audio");
        host.Document.AddMutationHooks(this, "source");
        for (MutableNode n = host.Document.Root; !n.IsNull; n = DomHost.NextInTree(n, host.Document.Root))
        {
            if (IsMedia(n) && n.IsConnected)
            {
                Inserted(n);
            }
        }
    }

    internal IMediaPlayback Playback { get; }

    internal long TasksRun => Loop?.TasksRun ?? 0;

    private HtmlEventLoop? Loop => _host.Loop;

    private bool FullyActive => !_disposed && _host.DefaultView is not null && Loop is not null;

    private double Now => _host.Seams.Clock.MonotonicMilliseconds;

    private static bool IsMedia(MutableNode n) => n.Namespace == ElementNamespace.Html && n.LocalName is "video" or "audio";

    private static bool IsSource(MutableNode n) => n.Namespace == ElementNamespace.Html && n.LocalName == "source";

    // ---- the tree ----

    public override void PostConnectionSteps(MutableNode connected)
    {
        if (IsMedia(connected))
        {
            Inserted(connected);
        }
        else if (IsSource(connected) && connected.Parent is { IsNull: false } parent && IsMedia(parent))
        {
            SourceInserted(parent);
        }
    }

    public override void InsertionSteps(MutableNode inserted)
    {
        if (IsSource(inserted) && inserted.Parent is { IsNull: false } parent && IsMedia(parent))
        {
            SourceInserted(parent);
        }
    }

    public override void CloningSteps(MutableNode copy, MutableNode source, bool subtree)
    {
        if (IsMedia(copy) && copy.HasAttribute("src"))
        {
            Inserted(copy);
        }
    }

    public override void RemovingSteps(MutableNode removed, MutableNode oldParent)
    {
        if (IsMedia(removed) && _host.TryGetObject(removed, out Dom.Node? node) && node is HTMLMediaElement { State: { } state })
        {
            // HTML §4.8.11.? "removed from a document": pause once it is clear the element was not merely moved.
            Loop?.QueueMicrotask(() =>
            {
                if (!removed.IsStale && !removed.IsConnected && state.Player is { Paused: false })
                {
                    Pause(state.Element);
                }
            });
        }
    }

    public override void AttributeChangeSteps(MutableNode element, string localName, AttributeNamespace ns, string? oldValue, string? value)
    {
        if (ns != AttributeNamespace.None || !IsMedia(element))
        {
            return;
        }

        switch (localName)
        {
            case "src" when value is not null:
                if (_host.Wrap(element) is HTMLMediaElement media)
                {
                    Load(media);
                }

                break;
            case "loop":
                if (_host.TryGetObject(element, out Dom.Node? node) && node is HTMLMediaElement { State.Player: { } player })
                {
                    player.Loop = value is not null;
                }

                break;
        }
    }

    private void Inserted(MutableNode node)
    {
        if (_host.Wrap(node) is HTMLMediaElement media && (media.State is null || media.State.Phase == 0 && !media.State.Opened)
            && (node.HasAttribute("src") || FirstSource(node) is not null))
        {
            Load(media);
        }
    }

    private void SourceInserted(MutableNode parent)
    {
        if (parent.HasAttribute("src") || _host.Wrap(parent) is not HTMLMediaElement media)
        {
            return;
        }

        if (media.State is not { } state || (state.Phase == 0 && !state.Opened))
        {
            Load(media);
        }
        else if (state.Exhausted)
        {
            // Every earlier candidate failed: go on with the new one (HTML "waiting" for another source).
            Select(state);
        }
    }

    private static MutableNode? FirstSource(MutableNode media)
    {
        for (MutableNode n = media.FirstChild; !n.IsNull; n = n.NextSibling)
        {
            if (IsSource(n))
            {
                return n;
            }
        }

        return null;
    }

    private MediaState StateOf(HTMLMediaElement element) => element.State ??= new MediaState(this, element);

    private IMediaPlayer? EnsurePlayer(MediaState state)
    {
        if (state.Player is { } existing)
        {
            return existing;
        }

        if (_players.Count >= MaxPlayers)
        {
            // Elements a page has thrown away give up their players.
            foreach (MediaState other in _players.ToArray())
            {
                MutableNode n = other.Element.MNode;
                if ((n.IsStale || !n.IsConnected) && other.Player is { Paused: true })
                {
                    Release(other);
                }
            }

            if (_players.Count >= MaxPlayers)
            {
                return null;
            }
        }

        HTMLMediaElement element = state.Element;
        IMediaPlayer player = Playback.CreatePlayer(_host.Seams.Clock);
        player.Volume = element.Volume;
        player.Muted = element.Muted;
        player.DefaultPlaybackRate = element.DefaultPlaybackRate;
        player.PlaybackRate = element.PlaybackRate;
        player.Loop = element.HasAttribute("loop");
        player.Event += type => OnEvent(state, player, type);
        state.Player = player;
        _players.Add(state);
        return player;
    }

    private void Release(MediaState state)
    {
        CancelFetch(state);
        DropBytes(state);
        state.Source = null;
        state.Opened = false;
        state.Phase = 0;
        _players.Remove(state);
        IMediaPlayer? player = state.Player;
        state.Player = null;
        state.ShowPoster = true;
        player?.Dispose();
        if (state.ShownFrame >= 0)
        {
            state.ShownFrame = -1;
            if (!_disposed && _host.CreatedLayout is IVideoLayout layout)
            {
                layout.VideoChanged(state.Element.MNode, static () => null);
            }
        }
    }

    private void DropBytes(MediaState state)
    {
        _bytes -= state.Bytes;
        state.Bytes = 0;
    }

    // ---- load() and resource selection (HTML §4.8.11.5) ----

    internal void Load(HTMLMediaElement element)
    {
        if (!FullyActive)
        {
            return;
        }

        MediaState state = StateOf(element);
        state.Generation++;
        CancelFetch(state);
        state.Deferred = false;
        state.TriedSources.Clear();
        bool had = state.Phase != 0 || state.Opened;
        state.Exhausted = false;
        if (had)
        {
            state.PlayRequested = false;
            RejectAll(state.Pending, "AbortError", "The load was interrupted by a new load request.");
            if (state.Opened && state.Player is { } opened)
            {
                opened.Close();
            }
            else
            {
                state.Player?.Pause();
                element.OwnerDocument!.QueueElementTask(() => Fire.Simple(element, "emptied"));
            }
        }

        DropBytes(state);
        state.Source = null;
        state.Opened = false;
        state.OriginClean = true;
        state.Phase = 0;
        state.CurrentSrc = string.Empty;
        state.CanAutoplay = true;
        state.ForgetTime();

        // NETWORK_NO_SOURCE from here until a resource is chosen, so a play() in the same script does not load again.
        state.Phase = element.MNode.HasAttribute("src") || FirstSource(element.MNode) is not null ? (ushort)3 : (ushort)0;
        if (element.PlaybackRate != element.DefaultPlaybackRate)
        {
            element.PlaybackRate = element.DefaultPlaybackRate;
        }

        Select(state);
        Pump();
    }

    // "await a stable state": the rest of the script that is running gets to set attributes and add sources first.
    private void Select(MediaState state)
    {
        state.Exhausted = false;
        int generation = ++state.Generation;
        Loop!.QueueMicrotask(() =>
        {
            if (generation != state.Generation || !FullyActive)
            {
                return;
            }

            MutableNode node = state.Element.MNode;
            if (node.IsStale)
            {
                return;
            }

            if (!node.HasAttribute("src") && FirstSource(node) is null)
            {
                Loop!.QueueTask(TaskSource.DomManipulation, () =>
                {
                    if (generation == state.Generation && state.Player is { } old)
                    {
                        old.Update();
                        if (generation == state.Generation && old.Paused)
                        {
                            Release(state);
                        }
                    }
                });
                return;
            }

            bool attribute = node.HasAttribute("src");
            state.Phase = 2;
            if (attribute)
            {
                state.CurrentSrc = Resolve(node.GetAttribute("src"))?.AbsoluteUri ?? node.GetAttribute("src") ?? string.Empty;
            }

            Loop!.QueueTask(TaskSource.DomManipulation, () => Start(state, generation, attribute));
        });
    }

    private void Start(MediaState state, int generation, bool attribute)
    {
        if (generation != state.Generation || !FullyActive)
        {
            return;
        }

        // The events a close queued in the player come before the new load's.
        state.Player?.Update();
        if (generation != state.Generation)
        {
            return;
        }

        if (EnsurePlayer(state) is null)
        {
            state.Phase = 3;
            RejectAll(state.Pending, "NotSupportedError", "Too many media elements are loaded.");
            Fire.Simple(state.Element, "error");
            return;
        }

        Fire.Simple(state.Element, "loadstart");
        if (generation != state.Generation)
        {
            return;
        }

        MutableNode node = state.Element.MNode;
        if (string.Equals(node.GetAttribute("preload"), "none", StringComparison.OrdinalIgnoreCase)
            && !node.HasAttribute("autoplay") && !state.PlayRequested)
        {
            state.Deferred = true;
            state.Phase = 1;
            Fire.Simple(state.Element, "suspend");
            return;
        }

        Continue(state, generation, attribute);
    }

    private void Continue(MediaState state, int generation, bool attribute)
    {
        MutableNode node = state.Element.MNode;
        if (attribute)
        {
            string? src = node.GetAttribute("src");
            FetchAndOpen(state, generation, string.IsNullOrEmpty(src) ? null : Resolve(src), () => OpenFailed(state));
            return;
        }

        for (MutableNode n = node.FirstChild; !n.IsNull; n = n.NextSibling)
        {
            if (!IsSource(n) || !state.TriedSources.Add(n.Key))
            {
                continue;
            }

            MutableNode candidate = n;
            string? src = n.GetAttribute("src");
            string? type = n.GetAttribute("type");
            string? media = n.GetAttribute("media");
            Uri? url = string.IsNullOrEmpty(src) ? null : Resolve(src);
            void Next()
            {
                if (_host.Wrap(candidate) is HTMLSourceElement source)
                {
                    Fire.Simple(source, "error");
                }

                if (generation == state.Generation)
                {
                    Continue(state, generation, attribute: false);
                }
            }

            if (url is null || (!string.IsNullOrEmpty(type) && Playback.CanPlayType(type).Length == 0)
                || (!string.IsNullOrEmpty(media) && _host.Scripting?.Environment.Seams is not null && !MatchesMedia(media)))
            {
                Loop!.QueueTask(TaskSource.DomManipulation, () =>
                {
                    if (generation == state.Generation)
                    {
                        Next();
                    }
                });
                return;
            }

            state.CurrentSrc = url.AbsoluteUri;
            FetchAndOpen(state, generation, url, Next);
            return;
        }

        state.Phase = 3;
        state.Exhausted = true;
    }

    private bool MatchesMedia(string query) => _host.DefaultView?.MatchMedia(query).Matches ?? true;

    private Uri? Resolve(string? src)
    {
        Uri? baseUrl = _host.Scripting?.Environment.BaseUrl ?? _host.DocumentUrl;
        if (src is null || baseUrl is null || Url.UrlParser.Parse(src, Url.UrlParser.Parse(baseUrl.AbsoluteUri, null)) is not { } record)
        {
            return null;
        }

        return Uri.TryCreate(record.Serialize(), UriKind.Absolute, out Uri? url) ? url : null;
    }

    // A resource that could not be fetched or is no media: the player is given nothing, and says so the way the element does.
    private void OpenFailed(MediaState state)
    {
        state.Opened = true;
        state.Player!.Open(Stream.Null);
        Touch(state);
    }

    private void FetchAndOpen(MediaState state, int generation, Uri? url, Action failed)
    {
        void Done(byte[]? bytes, bool originClean)
        {
            if (generation != state.Generation || !FullyActive || state.Player is not { } player)
            {
                return;
            }

            if (bytes is null || bytes.Length == 0 || _bytes + bytes.Length > MaxDocumentBytes)
            {
                failed();
                return;
            }

            state.OriginClean = originClean;
            state.Bytes = bytes.Length;
            _bytes += bytes.Length;
            player.Open(new MemoryStream(bytes, writable: false));
            state.Opened = true;
            if (player.ErrorCode != 0 && !state.Element.MNode.HasAttribute("src"))
            {
                Discard(state, player);
                failed();
                return;
            }

            Touch(state);
        }

        void Later(Action steps) => Loop!.QueueTask(TaskSource.Networking, () =>
        {
            if (generation == state.Generation)
            {
                steps();
            }
        });

        if (url is null)
        {
            Later(failed);
            return;
        }

        WebContext? environment = _host.Scripting?.Environment;
        if (url.Scheme == "blob" && environment is not null)
        {
            string address = url.AbsoluteUri;
            if (environment.BlobUrls.ResolveMediaSource(address) is { } source)
            {
                Later(() =>
                {
                    state.Source = source;
                    state.Opened = true;
                    source.Attach(state);
                    state.Player!.Open(source.Backend!);
                    if (state.Element.DefaultStartPosition > 0)
                    {
                        state.Player.CurrentTime = state.Element.DefaultStartPosition;
                    }

                    Touch(state);
                });
                return;
            }

            Files.Blob? blob = environment.BlobUrls.Resolve(address);
            Later(() => Done(blob?.Bytes_.Span.ToArray(), originClean: true));
            return;
        }

        if (url.Scheme == "data")
        {
            Url.UrlRecord? record = Url.UrlParser.Parse(url.AbsoluteUri, null);
            byte[]? body = record is null ? null : Fetch.DataUrl.Process(record)?.Body;
            Later(() => Done(body, originClean: true));
            return;
        }

        HtmlEventLoop loop = Loop!;
        var cancel = new CancellationTokenSource();
        state.Fetch = cancel;
        state.FetchCounted = true;
        loop.BeginExternal();
        Task<(byte[]? Bytes, bool OriginClean)> fetch = FetchAsync(
            _host.Seams.Resolver, url, _host.DocumentUrl, state.Element.GetAttribute("crossorigin"),
            Math.Min(MaxResourceBytes, MaxDocumentBytes - _bytes), cancel.Token);
        fetch.ContinueWith(
            t => loop.QueueTask(TaskSource.Networking, () =>
            {
                if (state.Fetch == cancel)
                {
                    CancelFetch(state);
                    if (t.IsCompletedSuccessfully)
                    {
                        Done(t.Result.Bytes, t.Result.OriginClean);
                    }
                    else
                    {
                        _ = t.Exception;
                        Done(null, false);
                    }
                }
            }),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void CancelFetch(MediaState state)
    {
        if (state.Fetch is { } cancel)
        {
            state.Fetch = null;
            cancel.Cancel();
        }

        if (state.FetchCounted)
        {
            state.FetchCounted = false;
            Loop?.EndExternal();
        }
    }

    // The request of a media element (HTML "potential-CORS request"). Redirects are followed here so that every address on the way counts:
    // one of another origin makes the bytes unreadable by script, unless the element asked with CORS and every response allowed it.
    internal static async Task<(byte[]? Bytes, bool OriginClean)> FetchAsync(
        IResourceResolver resolver, Uri url, Uri? document, string? crossOrigin, long limit, CancellationToken token, bool requireSameOrigin = false)
    {
        string? origin = document is null ? null : WebContext.OriginOf(document);
        bool cors = crossOrigin is not null;
        bool credentials = string.Equals(crossOrigin, "use-credentials", StringComparison.OrdinalIgnoreCase);
        bool clean = true;
        for (int redirects = 0; redirects <= MaxRedirects; redirects++)
        {
            // Only the first address may be a file: a redirect goes to the network.
            if (url.Scheme is not ("http" or "https") && (redirects > 0 || url.Scheme != "file"))
            {
                return (null, false);
            }

            bool sameOrigin = origin is not null && origin != "null" && WebContext.OriginOf(url) == origin;
            if (requireSameOrigin && !sameOrigin)
            {
                return (null, false);
            }

            var request = new ResourceRequest(url, ResourceKind.Media)
            {
                Mode = cors ? "cors" : requireSameOrigin ? "same-origin" : "no-cors",
                Credentials = !cors || credentials ? "include" : "same-origin",
                Redirect = "manual",
                InitiatorOrigin = origin,
                Referrer = document is null ? null : sameOrigin ? new Uri(document.GetLeftPart(UriPartial.Query)) : new Uri(document.GetLeftPart(UriPartial.Authority) + "/"),
                Headers = cors && !sameOrigin ? [new("Origin", origin ?? "null")] : [],
            };
            using ResourceResponse response = await resolver.FetchAsync(request, token).ConfigureAwait(false);

            // A resolver that followed redirects itself says where it ended up.
            Uri final = response.FinalUrl ?? url;
            if (!sameOrigin || WebContext.OriginOf(final) != origin)
            {
                if (!cors)
                {
                    clean = false;
                }
                else if (!Allows(response, origin ?? "null", credentials))
                {
                    return (null, false);
                }
            }

            if (response.Status is 301 or 302 or 303 or 307 or 308 && Header(response, "Location") is { } location
                && Uri.TryCreate(url, location, out Uri? next))
            {
                url = next;
                continue;
            }

            if (response.Status is < 200 or > 299)
            {
                return (null, false);
            }

            using var buffer = new MemoryStream();
            byte[] chunk = new byte[64 * 1024];
            int read;
            while ((read = await response.Body.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > limit)
                {
                    return (null, false);
                }

                buffer.Write(chunk, 0, read);
            }

            return (buffer.ToArray(), clean);
        }

        return (null, false);
    }

    private static string? Header(ResourceResponse response, string name)
    {
        foreach (KeyValuePair<string, string> header in response.Headers)
        {
            if (string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return header.Value;
            }
        }

        return null;
    }

    private static bool Allows(ResourceResponse response, string origin, bool credentials)
    {
        string? allowed = Header(response, "Access-Control-Allow-Origin");
        return credentials
            ? allowed == origin && Header(response, "Access-Control-Allow-Credentials") == "true"
            : allowed == "*" || allowed == origin;
    }

    // Takes a candidate that would not open back out of the player, without the element hearing of it.
    private void Discard(MediaState state, IMediaPlayer player)
    {
        state.Silenced = true;
        try
        {
            player.Close();
            player.Update();
            if (state.PlayRequested)
            {
                player.Play();
                player.Update();
            }
        }
        finally
        {
            state.Silenced = false;
        }

        state.Opened = false;
        DropBytes(state);
    }

    // ---- play, pause, autoplay ----

    private bool MayPlay(HTMLMediaElement element) =>
        element.Muted || Playback.AllowsAutoplayWithSound || _host.Activation.HasSticky;

    internal Task Play(HTMLMediaElement element)
    {
        if (!FullyActive)
        {
            return Task.FromException(WebErrors.Dom("The document is not active.", "NotSupportedError"));
        }

        if (!MayPlay(element))
        {
            return Task.FromException(WebErrors.Dom("play() needs a user gesture unless the media is muted.", "NotAllowedError"));
        }

        MediaState state = StateOf(element);
        if (state.Error is { Code: 4 })
        {
            return Task.FromException(WebErrors.Dom("The element has no supported sources.", "NotSupportedError"));
        }

        MutableNode node = element.MNode;
        if (state.Phase == 0 && !state.Opened && (node.HasAttribute("src") || FirstSource(node) is not null))
        {
            Load(element);
        }

        if (EnsurePlayer(state) is not { } player)
        {
            return Task.FromException(WebErrors.Dom("Too many media elements are loaded.", "NotSupportedError"));
        }

        state.PlayRequested = true;
        state.CanAutoplay = false;
        if (state.Deferred)
        {
            state.Deferred = false;
            state.Phase = 2;
            Continue(state, state.Generation, node.HasAttribute("src"));
        }

        var promise = new TaskCompletionSource();
        bool playing = !player.Paused;
        state.Pending.Add(promise);
        player.Play();
        if (playing && state.ReadyState >= 3)
        {
            element.OwnerDocument!.QueueElementTask(() => ResolveAll(state));
        }

        Touch(state);
        return promise.Task;
    }

    internal void Pause(HTMLMediaElement element)
    {
        if (!FullyActive)
        {
            return;
        }

        MediaState? state = element.State;
        MutableNode node = element.MNode;
        if ((state is null || (state.Phase == 0 && !state.Opened)) && !node.IsStale && (node.HasAttribute("src") || FirstSource(node) is not null))
        {
            Load(element);
            state = element.State;
        }

        if (state is null)
        {
            return;
        }

        state.PlayRequested = false;
        state.CanAutoplay = false;
        if (state.Player is { Paused: false } player)
        {
            state.Aborted.AddRange(state.Pending);
            state.Pending.Clear();
            state.ForgetTime();
            player.Pause();
            Touch(state);
        }
    }

    private static void ResolveAll(MediaState state)
    {
        List<TaskCompletionSource> promises = state.Pending;
        state.Pending = [];
        foreach (TaskCompletionSource promise in promises)
        {
            promise.TrySetResult();
        }
    }

    private static void RejectAll(List<TaskCompletionSource> promises, string name, string message)
    {
        TaskCompletionSource[] all = [.. promises];
        promises.Clear();
        foreach (TaskCompletionSource promise in all)
        {
            promise.TrySetException(WebErrors.Dom(message, name));
        }
    }

    private void OnEvent(MediaState state, IMediaPlayer player, string type)
    {
        // The element says when loading starts: the fetch comes before the player hears of the resource.
        if (state.Silenced || type == "loadstart" || state.Player != player || _disposed)
        {
            return;
        }

        state.ForgetTime();
        state.PollUntil = Now + PollWindow;
        state.Sought |= type == "seeking";
        HTMLMediaElement element = state.Element;
        if (type == "loadedmetadata" && state.Source is null && element.DefaultStartPosition > 0)
        {
            player.CurrentTime = element.DefaultStartPosition;
        }

        Fire.Simple(element, type);
        if (state.Player != player)
        {
            return;
        }

        switch (type)
        {
            case "playing":
                ResolveAll(state);
                break;
            case "pause":
                RejectAll(state.Aborted, "AbortError", "The play() request was interrupted by a call to pause().");
                RejectAll(state.Pending, "AbortError", "Playback was paused.");
                break;
            case "error" when player.ErrorCode == 4:
                RejectAll(state.Pending, "NotSupportedError", "The element has no supported sources.");
                break;
            case "canplaythrough" when state.CanAutoplay && player.Paused && element.HasAttribute("autoplay") && MayPlay(element):
                state.CanAutoplay = false;
                player.Play();
                Pump();
                break;
        }
    }

    // ---- the picture ----

    // Tells layout which videos show another frame; a layout made after the frames gets them all.
    internal void ShowFrames(bool all = false)
    {
        if (_host.CreatedLayout is not IVideoLayout layout)
        {
            return;
        }

        foreach (MediaState state in _players.ToArray())
        {
            if (state.Element is not HTMLVideoElement)
            {
                continue;
            }

            long id = state.Picture()?.Id ?? -1;
            if (id != state.ShownFrame || (all && id >= 0))
            {
                state.ShownFrame = id;
                layout.VideoChanged(state.Element.MNode, state.Picture);
            }
        }
    }

    // ---- the players' clock ----

    internal void Touch(MediaState state)
    {
        state.PollUntil = Now + PollWindow;
        Pump();
    }

    internal void Pump()
    {
        if (_tickQueued || _disposed || Loop is not { } loop)
        {
            return;
        }

        _tickQueued = true;
        _timer?.Dispose();
        _timer = null;
        loop.QueueTask(TaskSource.DomManipulation, Tick);
    }

    private void Tick()
    {
        _tickQueued = false;
        if (_disposed)
        {
            return;
        }

        foreach (MediaState state in _players.ToArray())
        {
            state.ForgetTime();
            state.Player?.Update();
            if (_disposed)
            {
                return;
            }

            RejectAll(state.Aborted, "AbortError", "The play() request was interrupted by a call to pause().");
            state.ForgetTime();
            state.Element.UpdateCues(normalPlayback: !state.Sought);
            state.Sought = state.Player?.Seeking ?? false;
        }

        ShowFrames();
        if (_disposed)
        {
            return;
        }

        double now = Now;
        foreach (MediaState state in _players)
        {
            if (state is { Opened: true, Player: { } p }
                && (p.Seeking || (!p.Paused && !p.Ended && p.ErrorCode == 0) || (p.ReadyState < 4 && p.ErrorCode == 0 && now < state.PollUntil)))
            {
                Arm();
                return;
            }
        }
    }

    private void Arm()
    {
        if (_timer is not null || _tickQueued || Loop is not { } loop)
        {
            return;
        }

        _scheduler ??= _host.Seams.Scheduler ?? new SystemScheduler(_host.Seams.Clock);
        _timer = _scheduler.Schedule(TimeSpan.FromMilliseconds(PollMilliseconds), () => loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            _timer = null;
            if (!_tickQueued)
            {
                Tick();
            }
        }));
    }

    // The document is going away: every player, and with it its decoders and audio device, goes now.
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer?.Dispose();
        _timer = null;
        foreach (MediaState state in _players.ToArray())
        {
            Release(state);
        }
    }
}
