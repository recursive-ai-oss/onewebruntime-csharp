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


    // Set while preload=none holds the chosen resource back.
    public Action? Resume;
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

    // Set while the resource is read by byte ranges.
    public RangeStream? Stream;
    public bool Downloading;

    // Set while the resource is a body of unknown length, read front to back.
    public LiveStream? Live;
    public bool DurationTold;
    // When the read now waiting on such a body was first seen, and whether "stalled" has been said of it.
    public double? WaitingSince;
    public bool Stalled;
    // When the resource was last asked for.
    public double RequestedAt;
    // Set while a looping stream of unknown length waits to be asked for again.
    public IDisposable? Again;
    // For a candidate source element: goes on to the next one, should the player fail to open this one later than in the call.
    public Action? NextCandidate;
    public long Reported;
    public double ReportedAt;
    public MediaSource? Source;
    public List<TaskCompletionSource> Pending = [];
    public List<TaskCompletionSource> Aborted = [];
    public HashSet<ulong> TriedSources = [];
    public CancellationTokenSource? Fetch;
    public bool FetchCounted;
    private MediaError? _error;
    private double _time;
    private long _timeTask = -1;

    // A stream of unknown length is loading until "suspend", whatever its player says of it.
    public ushort NetworkState => !Opened || Player is not { } p ? Phase
        : p.NetworkState is 1 or 2 && Live is not null ? (ushort)(Downloading ? 2 : 1)
        : p.NetworkState == 1 && Stream is { Fetching: true } ? (ushort)2 : (ushort)p.NetworkState;

    // Played to the end of a stream of unknown length, which the player has not kept: only a new request plays it again.
    public bool Spent(IMediaPlayer player) => Live is not null && Opened && player.Ended;

    // A stream of unknown length has no end to speak of until the player finds one.
    public double Duration(IMediaPlayer player) =>
        Live is not null && player.ReadyState >= 1 && !double.IsFinite(player.Duration) ? double.PositiveInfinity : player.Duration;

    // As browsers have it for such a stream: everything from the start, with no end. The player's own answer once it knows the end.
    public IReadOnlyList<MediaRange> Seekable(IMediaPlayer player) =>
        double.IsPositiveInfinity(Duration(player)) && Live is not null ? [new MediaRange(0, double.PositiveInfinity)] : player.Seekable;

    // What has arrived of a resource read by ranges, as times: an estimate from the bytes, as browsers make for a plain file.
    public IReadOnlyList<MediaRange> Buffered(IMediaPlayer player)
    {
        double duration = player.Duration;
        if (Stream is not { } stream || !double.IsFinite(duration))
        {
            return player.Buffered;
        }

        double length = stream.Length;
        return stream.Held().ConvertAll(r => new MediaRange(r.Start / length * duration, r.End / length * duration));
    }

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

    // What a video element shows: its current frame, or null while there is none or its poster stands (HTML §4.8.9). While it seeks
    // or waits for data the ready state is back at HAVE_METADATA and the player still has the last frame, which the element shows.
    public MediaFrame? Picture()
    {
        if (!Opened || Player is not { ReadyState: >= 1 } player)
        {
            return null;
        }

        ShowPoster &= player.Paused && !player.Seeking && player.CurrentTime <= 0;
        return !(ShowPoster && Element.HasAttribute("poster")) && player.TryGetFrame(out MediaFrame frame) ? frame : null;
    }

    public void Seek(double time, bool fast = false)
    {
        if (Player is { } spent && Spent(spent))
        {
            // A loop that waits to start over goes on playing from here.
            Host.Restart(this, play: Again is not null);
            return;
        }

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
    private const double PollMilliseconds = 16;
    private const double PollWindow = 5000;
    private const double SlowPollMilliseconds = 250;     // a player still short of data after the window: a slow network or decoder; not work the page waits on
    private const double ProgressMilliseconds = 350;

    private readonly DomHost _host;
    private readonly List<MediaState> _players = [];
    private IScheduler? _scheduler;
    private IScheduledCallback? _timer;
    private bool _timerIsSlow;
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
                Guard(n);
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

    // ---- the built-in controls ----

    private static readonly System.Collections.Frozen.FrozenSet<string> MediaEvents = System.Collections.Frozen.FrozenSet.ToFrozenSet(
    [
        "abort", "canplay", "canplaythrough", "durationchange", "emptied", "ended", "error", "loadeddata", "loadedmetadata", "loadstart", "pause", "play",
        "playing", "progress", "ratechange", "resize", "seeked", "seeking", "stalled", "suspend", "timeupdate", "volumechange", "waiting",
    ], StringComparer.Ordinal);

    private readonly HashSet<EventTarget> _guarded = [];

    // The renderer's controls are a view of the element: it keeps state of its own to draw them, and raises media events for that state. The page
    // must see only the element's own, so a capture listener stops the others. It stands on the window, or on the shadow root that holds the
    // element (media events do not leave one), and has to be registered before any capture listener of the page's there.
    private void Guard(MutableNode media)
    {
        MutableNode root = media;
        while (!root.Parent.IsNull)
        {
            root = root.Parent;
        }

        Guard(root == _host.Document.Root ? _host.DefaultView : _host.Wrap(root));
    }

    // document.open() takes every listener away, these too.
    internal void ListenersErased()
    {
        _guarded.Clear();
        foreach (MediaState state in _players)
        {
            Guard(state.Element.MNode);
        }
    }

    // The page is about to listen in the capture phase.
    internal void GuardBefore(EventTarget target, string type)
    {
        if (target is Window or ShadowRoot && MediaEvents.Contains(type))
        {
            Guard(target);
        }
    }

    private void Guard(EventTarget? target)
    {
        if (target is null || !_guarded.Add(target))
        {
            return;
        }

        foreach (string type in MediaEvents)
        {
            target.AddEventListener(type, new ViewEvents(), true);
        }
    }

    private sealed class ViewEvents : EventListener
    {
        public void HandleEvent(Event @event)
        {
            if (@event is { IsTrusted: true, FromPlatform: false, Target: HTMLMediaElement })
            {
                @event.StopImmediatePropagation();
            }
        }
    }

    private bool _notifying;

    // Tells the controls to read the element again.
    internal void Notify(HTMLMediaElement element)
    {
        if (_disposed || _notifying || _host.CreatedLayout is not IVideoLayout layout || element.MNode.IsStale || !element.MNode.IsConnected)
        {
            return;
        }

        _notifying = true;
        try
        {
            layout.MediaElementChanged(element);
        }
        finally
        {
            _notifying = false;
        }
    }

    // ---- the tree ----

    public override void PostConnectionSteps(MutableNode connected)
    {
        if (IsMedia(connected))
        {
            Guard(connected);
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
            // The parser gives an element its attributes before the element is in the tree, so it is not yet known whose it is (template
            // contents load nothing); its connection starts the load.
            case "src" when value is not null && (!element.Parent.IsNull || HtmlHooks.ScriptWriteDepth > 0):
                if (_host.Wrap(element) is HTMLMediaElement media)
                {
                    Load(media);
                }

                break;
            case "loop":
                if (_host.TryGetObject(element, out Dom.Node? node) && node is HTMLMediaElement { State.Player: { } player })
                {
                    player.Loop = value is not null && node is HTMLMediaElement { State.Live: null };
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
        player.PreservesPitch = element.PreservesPitch;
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
        state.Resume = null;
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

    // Also ends the range requests of a stream, which wakes the player's threads: before the player is closed, which waits for them.
    private void DropBytes(MediaState state)
    {
        state.Stream?.Dispose();
        state.Stream = null;
        state.Live?.Dispose();
        state.Live = null;
        CancelLoop(state);
        state.DurationTold = false;
        state.WaitingSince = null;
        state.Stalled = false;
        state.Downloading = false;
        _bytes -= state.Bytes;
        state.Bytes = 0;
    }

    // ---- load() and resource selection (HTML §4.8.11.5) ----

    internal void Load(HTMLMediaElement element) => Load(element, restart: false);

    // restart: the library asks again for a stream the player did not keep. To the page that is the same playback, so its rate stays.
    private void Load(HTMLMediaElement element, bool restart)
    {
        if (!FullyActive || !_host.Loads(element.MNode))
        {
            return;
        }

        MediaState state = StateOf(element);
        state.Generation++;
        state.NextCandidate = null;
        CancelFetch(state);
        state.Resume = null;
        state.TriedSources.Clear();
        bool had = state.Phase != 0 || state.Opened;
        DropBytes(state);
        state.Exhausted = false;
        if (state.Player is { } kept)
        {
            // A stream of unknown length had it off.
            kept.Loop = element.MNode.HasAttribute("loop");
        }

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

        state.Source = null;
        state.Opened = false;
        state.OriginClean = true;
        state.Phase = 0;
        state.CurrentSrc = string.Empty;
        state.CanAutoplay = true;
        state.ForgetTime();

        // NETWORK_NO_SOURCE from here until a resource is chosen, so a play() in the same script does not load again.
        state.Phase = element.MNode.HasAttribute("src") || FirstSource(element.MNode) is not null ? (ushort)3 : (ushort)0;
        if (!restart && element.PlaybackRate != element.DefaultPlaybackRate)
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
        if (src is null || baseUrl is null || Url.UrlParser.Parse(src, Url.UrlParser.Parse(baseUrl.AbsoluteUri, null), _host.DocumentObject?.UrlEncoding) is not { } record)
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
        // The player is given the resource: false when a candidate source did not open and the next one is up.
        bool Open(Stream content, long held, bool originClean)
        {
            state.OriginClean = originClean;
            state.Bytes = held;
            _bytes += held;
            IMediaPlayer player = state.Player!;
            state.NextCandidate = Candidate();
            player.Open(content);
            state.Opened = true;
            if (player.ErrorCode != 0 && !state.Element.MNode.HasAttribute("src"))
            {
                Discard(state, player);
                failed();
                return false;
            }

            Touch(state);
            return true;
        }

        Action? Candidate() => state.Element.MNode.HasAttribute("src") ? null : failed;

        void Done(byte[]? bytes, bool originClean)
        {
            if (generation != state.Generation || !FullyActive || state.Player is null)
            {
                return;
            }

            if (bytes is null || bytes.Length == 0 || _bytes + bytes.Length > MaxDocumentBytes)
            {
                failed();
                return;
            }

            Open(new MemoryStream(bytes, writable: false), bytes.Length, originClean);
        }

        void Streamed(RangeStream stream, bool originClean)
        {
            if (generation != state.Generation || !FullyActive || state.Player is not { } player)
            {
                return;
            }

            long held = Math.Min(stream.Length, (long)RangeStream.MaxSegments * RangeStream.SegmentSize);
            if (_bytes + held > MaxDocumentBytes)
            {
                DropBytes(state);
                failed();
                return;
            }

            // A read on the loop, where the requests are made, would wait for itself.
            stream.NoWaitThread = Environment.CurrentManagedThreadId;
            state.OriginClean = originClean;
            state.Bytes = held;
            _bytes += held;
            state.NextCandidate = Candidate();
            player.Open(stream);
            state.Opened = true;
            if (player.ErrorCode != 0 && !state.Element.MNode.HasAttribute("src"))
            {
                Discard(state, player);
                failed();
                return;
            }

            string? preload = state.Element.GetAttribute("preload");
            stream.ReadAhead(eager: state.PlayRequested || state.Element.HasAttribute("autoplay")
                || !string.Equals(preload, "metadata", StringComparison.OrdinalIgnoreCase));
            state.Downloading = true;
            Touch(state);
        }

        void Unbounded(LiveStream stream, bool originClean)
        {
            if (generation != state.Generation || !FullyActive || state.Player is not { } player)
            {
                return;
            }

            // A read on the loop, where the element lets go of the stream, would never be woken.
            stream.NoWaitThread = Environment.CurrentManagedThreadId;

            // The player cannot go back to loop it; the library asks again at the end instead.
            player.Loop = false;
            state.Downloading = true;
            Open(stream, 64 * 1024, originClean);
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

        // preload=none: the resource is chosen, and fetched only when something plays it. A blob: URL is local (a MediaSource or a
        // Blob), and HTML holds only a remote resource back; a MediaSource left unopened would never be filled.
        if (url.Scheme != "blob" && string.Equals(state.Element.GetAttribute("preload"), "none", StringComparison.OrdinalIgnoreCase)
            && !state.Element.HasAttribute("autoplay") && !state.PlayRequested)
        {
            state.Resume = () => FetchAndOpen(state, generation, url, failed);
            state.Phase = 1;
            Fire.Simple(state.Element, "suspend");
            return;
        }

        WebContext? environment = _host.Scripting?.Environment;
        if (url.Scheme is "blob" or "data" && _host.Scripting?.PolicyRefuses(new ResourceRequest(url, ResourceKind.Media)) == true)
        {
            Later(failed);
            return;
        }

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
        state.RequestedAt = Now;
        loop.BeginExternal();

        // Runs on the loop once the task has finished, unless the load has been given up.
        void Then<T>(Task<T> task, Action<Task<T>> steps, Action<T>? abandoned = null) => task.ContinueWith(
            t => loop.QueueTask(TaskSource.Networking, () =>
            {
                if (state.Fetch == cancel)
                {
                    steps(t);
                }
                else if (t.IsCompletedSuccessfully)
                {
                    abandoned?.Invoke(t.Result);
                }
                else
                {
                    _ = t.Exception;
                }
            }),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        bool ranges = url.Scheme is "http" or "https" && state.Player!.CanStream;
        bool unbounded = url.Scheme is "http" or "https" && state.Player!.CanStreamUnbounded;
        Task<MediaContent> fetch = MediaFetch.ContentAsync(
            _host.Seams.Resolver, url, _host.DocumentUrl, state.Element.GetAttribute("crossorigin"),
            MaxResourceBytes, Math.Max(0, MaxDocumentBytes - _bytes), ranges, action => loop.QueueTask(TaskSource.Networking, action), _host.Scripting?.ReferrerPolicy, cancel.Token,
            destination: state.Element is HTMLVideoElement ? "video" : "audio", live: unbounded ? cancel : null);
        Then(
            fetch,
            t =>
            {
                if (!t.IsCompletedSuccessfully)
                {
                    _ = t.Exception;
                    CancelFetch(state);
                    Done(null, false);
                    return;
                }

                MediaContent content = t.Result;
                if (content.Live is { } live)
                {
                    // The request goes on: its token is the stream's to cancel now.
                    state.Fetch = null;
                    CancelFetch(state);
                    state.Live = live;
                    Unbounded(live, content.OriginClean);
                    return;
                }

                if (content.Stream is not { } stream)
                {
                    if (content.Endless)
                    {
                        _host.Scripting?.Console.Warn("A live media stream was not played: the media player takes no stream of unknown length.");
                    }

                    CancelFetch(state);
                    Done(content.Bytes, content.OriginClean);
                    return;
                }

                CancelFetch(state);
                state.Stream = stream;
                Streamed(stream, content.OriginClean);
            },
            content =>
            {
                content.Stream?.Dispose();
                content.Live?.Dispose();
            });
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

    // Takes a candidate that would not open back out of the player, without the element hearing of it.
    private void Discard(MediaState state, IMediaPlayer player)
    {
        state.NextCandidate = null;
        DropBytes(state);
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

        if (state.Spent(player))
        {
            Load(element, restart: true);
        }

        state.PlayRequested = true;
        state.CanAutoplay = false;
        state.Stream?.ReadAhead(eager: true);
        if (state.Resume is { } resume)
        {
            state.Resume = null;
            state.Phase = 2;
            resume();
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

    // Makes the request of an ended stream again, as load() does, events and all.
    internal void Restart(MediaState state, bool play)
    {
        Load(state.Element, restart: true);
        state.CanAutoplay = false;
        if (play && state.Player is { } player)
        {
            state.PlayRequested = true;
            player.Play();
            Touch(state);
        }
    }

    // At most one request a second: a stream that is over at once, or breaks off, would otherwise be asked for as fast as the server answers.
    private const double LoopMilliseconds = 1000;

    private void LoopLive(MediaState state)
    {
        double wait = state.RequestedAt + LoopMilliseconds - Now;
        if (wait <= 0)
        {
            Restart(state, play: true);
            return;
        }

        HtmlEventLoop loop = Loop!;
        IDisposable? timer = null;
        _scheduler ??= _host.Seams.Scheduler ?? new SystemScheduler(_host.Seams.Clock);
        state.Again = timer = _scheduler.Schedule(TimeSpan.FromMilliseconds(wait), () => loop.QueueTask(TaskSource.Networking, () =>
        {
            // Given up meanwhile: paused, sought, played, loaded again or released.
            if (!ReferenceEquals(state.Again, timer) || !FullyActive)
            {
                return;
            }

            CancelLoop(state);
            if (state.Element.HasAttribute("loop"))
            {
                Restart(state, play: true);
            }
            else
            {
                Fire.Simple(state.Element, "ended");
            }
        }));
    }

    private static void CancelLoop(MediaState state)
    {
        state.Again?.Dispose();
        state.Again = null;
    }

    internal void PauseAll()
    {
        foreach (MediaState state in _players.ToArray())
        {
            Pause(state.Element);
        }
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
        CancelLoop(state);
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
        if (type == "loadedmetadata")
        {
            state.NextCandidate = null;
        }
        else if (type == "error" && state.NextCandidate is { } next && player.ReadyState == 0)
        {
            Discard(state, player);
            next();
            return;
        }

        state.Sought |= type == "seeking";
        HTMLMediaElement element = state.Element;

        // A looping element does not end, unless the stream had nothing to play: asking again would only repeat that.
        if (type == "ended" && state.Live is not null && element.HasAttribute("loop")
            && (player.CurrentTime > 0 || (double.IsFinite(player.Duration) && player.Duration > 0)))
        {
            LoopLive(state);
            return;
        }

        if (type == "loadedmetadata" && element.DefaultStartPosition > 0)
        {
            // A media source player has had it since it was attached. Either way it is used once: the next resource starts at its start.
            if (state.Source is null)
            {
                player.CurrentTime = element.DefaultStartPosition;
            }

            element.DefaultStartPosition = 0;
            state.ForgetTime();
        }

        state.DurationTold |= type == "durationchange";
        if (type == "loadedmetadata" && state.Live is not null && !state.DurationTold)
        {
            // The player's duration has not changed from unknown, the element's has: to infinity.
            state.DurationTold = true;
            Fire.Simple(element, "durationchange");
            if (state.Player != player)
            {
                return;
            }
        }
        else if (type == "error")
        {
            state.Live?.Dispose();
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

        if (all)
        {
            foreach (MediaState state in _players.ToArray())
            {
                Notify(state.Element);
            }
        }

        foreach (MediaState state in _players.ToArray())
        {
            if (state.Element is not HTMLVideoElement)
            {
                continue;
            }

            long id = state.Picture()?.Id ?? -1;
            if ((id != state.ShownFrame && (id >= 0 || state.ShownFrame != -1)) || (all && id >= 0))
            {
                state.ShownFrame = id;
                layout.VideoChanged(state.Element.MNode, state.Picture);
            }
        }
    }

    // The cues that show changed: the picture is painted again, captions and all.
    internal void CaptionsChanged(MediaState state)
    {
        if (state.ShownFrame >= 0)
        {
            state.ShownFrame = -2;
            Pump();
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
            ReportProgress(state);
        }

        ShowFrames();
        if (_disposed)
        {
            return;
        }

        double now = Now;
        bool waiting = false;
        foreach (MediaState state in _players)
        {
            if (state is not { Opened: true, Player: { } p })
            {
                continue;
            }

            bool unready = p.ReadyState < 4 && p.ErrorCode == 0;
            if (state.Downloading || state.Stream is { Fetching: true } || p.Seeking || (!p.Paused && !p.Ended && p.ErrorCode == 0) || (unready && now < state.PollUntil))
            {
                Arm(slow: false);
                return;
            }

            // Nothing but Update() raises a player's events, so one that may still become ready is asked for as long as that is so.
            waiting |= unready;
        }

        if (waiting)
        {
            Arm(slow: true);
        }
    }

    // HTML "progress" while bytes arrive (every 350 ms) and "suspend" when they stop.
    private void ReportProgress(MediaState state)
    {
        if (state is not { Opened: true } || (state.Stream is null && state.Live is null))
        {
            return;
        }

        RangeStream? stream = state.Stream;
        LiveStream? live = state.Live;

        // After an error there is nothing to report.
        if (live is { Closed: true })
        {
            state.Downloading = false;
            return;
        }

        long received = stream?.Received ?? live!.Received;

        // Until the player knows what it has, it will ask for more: a pause between its requests is not a suspended download. A live stream is
        // read a little at a time, so it is suspended only after three seconds with nothing asked for.
        bool fetching = (stream is not null ? stream.Fetching
            : !live!.Ended && (live.Waiting || received != state.Reported || Now - state.ReportedAt < 3000))
            || state.Player is { ReadyState: 0, ErrorCode: 0 };
        if (received != state.Reported && (!fetching || Now - state.ReportedAt >= ProgressMilliseconds))
        {
            state.Reported = received;
            state.ReportedAt = Now;
            state.Downloading = true;
            state.WaitingSince = null;
            state.Stalled = false;
            Fire.Simple(state.Element, "progress");
        }

        if (state.Stream != stream || state.Live != live)
        {
            return;
        }

        if (fetching)
        {
            state.Downloading = true;

            // HTML "stalled": a read that has had nothing for three seconds.
            if (live is { Waiting: true } && !state.Stalled && Now - (state.WaitingSince ??= Now) >= 3000)
            {
                state.Stalled = true;
                Fire.Simple(state.Element, "stalled");
            }
        }
        else if (state.Downloading)
        {
            state.Downloading = false;
            Fire.Simple(state.Element, "suspend");
        }
    }

    private void Arm(bool slow)
    {
        if (_timer is not null && _timerIsSlow && !slow)
        {
            _timer.Dispose();
            _timer = null;
        }

        if (_timer is not null || _tickQueued || Loop is not { } loop)
        {
            return;
        }

        _scheduler ??= _host.Seams.Scheduler ?? new SystemScheduler(_host.Seams.Clock);
        _timerIsSlow = slow;
        Action tick = () => loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            _timer = null;
            if (!_tickQueued)
            {
                Tick();
            }
        });
        // A player that may never become ready must not keep a page that is otherwise done from going idle.
        _timer = slow && _scheduler is IBackgroundScheduler idle
            ? idle.ScheduleInBackground(TimeSpan.FromMilliseconds(SlowPollMilliseconds), tick)
            : _scheduler.Schedule(TimeSpan.FromMilliseconds(slow ? SlowPollMilliseconds : PollMilliseconds), tick);
    }

    // A stream of unknown length is still coming in.
    internal bool HasLiveRequest => _players.Exists(static state => state.Live is { Ended: false, Closed: false });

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
