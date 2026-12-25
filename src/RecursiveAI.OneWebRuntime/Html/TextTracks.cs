using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Media;
using RecursiveAI.OneWebRuntime.Webvtt;

// Text tracks (HTML §4.8.11.11): the tracks of a media element, their cues, the loading of track elements and the events cues raise as
// playback passes them. Nothing draws cues.

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class HTMLMediaElement
    {
        private TextTrackList? _textTracks;
        private List<TextTrack>? _addedTracks;

        // The playback position when the cues were last looked at.
        private double _cueTime;

        /// <summary><c>textTracks</c>: the tracks of the <c>track</c> children in tree order, then those of <c>addTextTrack</c>.</summary>
        public virtual partial TextTrackList TextTracks => _textTracks ??= TextTrackList.Of(this);

        /// <summary><c>addTextTrack(kind, label, language)</c>.</summary>
        public virtual partial TextTrack AddTextTrack(TextTrackKind kind, string label, string language)
        {
            TextTrack track = TextTrack.Added(this, kind, label ?? string.Empty, language ?? string.Empty);
            (_addedTracks ??= []).Add(track);
            TrackListEvent("addtrack", track);
            return track;
        }

        internal List<TextTrack> Tracks()
        {
            var tracks = new List<TextTrack>();
            for (Dom.Node? child = FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is HTMLTrackElement element)
                {
                    tracks.Add(element.Track);
                }
            }

            if (_addedTracks is not null)
            {
                tracks.AddRange(_addedTracks);
            }

            return tracks;
        }

        internal void TrackListEvent(string type, TextTrack track) => OwnerDocument!.QueueElementTask(() =>
        {
            var init = new TrackEventInit { Track = new Union<VideoTrack, AudioTrack, TextTrack>(track) };
            Fire.Dispatch(TextTracks, new TrackEvent(type, init));
        });

        // "Time marches on" (HTML §4.8.11.8). normalPlayback says the position got here by playing, so cues that began and ended since the
        // last look are reported too, and pauseOnExit applies.
        internal void UpdateCues(bool normalPlayback)
        {
            List<TextTrack> tracks = Tracks();
            if (tracks.Count == 0)
            {
                return;
            }

            double now = CurrentTime;
            double last = _cueTime;
            _cueTime = now;
            bool played = normalPlayback && now >= last && !Seeking;
            List<(double Time, int Track, bool Exit, TextTrackCue Cue)>? events = null;
            List<TextTrack>? changed = null;
            bool pause = false;
            for (int i = 0; i < tracks.Count; i++)
            {
                TextTrack track = tracks[i];
                if (track.Mode == TextTrackMode.Disabled)
                {
                    continue;
                }

                bool differs = false;
                foreach (TextTrackCue cue in track.AllCues)
                {
                    double start = cue.StartTime;
                    double end = cue.EndTime;
                    bool current = start <= now && end > now;
                    bool missed = !current && !cue.Active && played && start >= last && end <= now && end > last;
                    if ((current != cue.Active) || missed)
                    {
                        differs = true;
                        events ??= [];
                        if (!cue.Active)
                        {
                            events.Add((start, i, false, cue));
                        }

                        if (!current)
                        {
                            events.Add((Math.Max(start, end), i, true, cue));
                            pause |= played && cue.PauseOnExit;
                        }

                        cue.Active = current;
                    }
                }

                if (differs)
                {
                    track.ListActive();
                    (changed ??= []).Add(track);
                }
            }

            if (changed is null)
            {
                return;
            }

            if (State is { } shown)
            {
                shown.Host.CaptionsChanged(shown);
            }

            if (pause && !Paused)
            {
                Pause();
            }

            events!.Sort(static (a, b) => a.Time != b.Time ? a.Time.CompareTo(b.Time)
                : a.Track != b.Track ? a.Track.CompareTo(b.Track) : a.Exit.CompareTo(b.Exit));
            OwnerDocument!.QueueElementTask(() =>
            {
                foreach ((_, _, bool exit, TextTrackCue cue) in events)
                {
                    Fire.Simple(cue, exit ? "exit" : "enter");
                }

                foreach (TextTrack track in changed)
                {
                    Fire.Simple(track, "cuechange");
                    if (track.Element is { } element)
                    {
                        Fire.Simple(element, "cuechange");
                    }
                }
            });
        }
    }

    public partial class HTMLTrackElement
    {
        private TextTrack? _track;

        /// <summary><c>track</c>: the text track this element stands for.</summary>
        public virtual partial TextTrack Track => _track ??= TextTrack.Of(this);

        /// <summary><c>readyState</c>: NONE, LOADING, LOADED or ERROR.</summary>
        public virtual partial ushort ReadyState => _track?.LoadState ?? None;
    }

    public partial class TrackEvent
    {
        private Union<VideoTrack, AudioTrack, TextTrack>? _track;

        private partial void Construct(string type, TrackEventInit? eventInitDict)
        {
            ArgumentNullException.ThrowIfNull(type);
            Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
            Inner.HostData = this;
            _track = eventInitDict?.Track;
        }

        /// <summary><c>track</c>.</summary>
        public virtual partial Union<VideoTrack, AudioTrack, TextTrack>? Track => _track;
    }

    public partial class TextTrackList
    {
        private HTMLMediaElement? _media;
        private bool _changeQueued;

        internal static TextTrackList Of(HTMLMediaElement media) => new() { _media = media };

        // The list of a SourceBuffer: a media source gives no tracks.
        internal static TextTrackList Empty() => new();

        private List<TextTrack> Items => _media?.Tracks() ?? [];

        /// <summary>The number of tracks.</summary>
        public virtual partial uint Length => (uint)Items.Count;

        /// <summary><c>getTrackById(id)</c>.</summary>
        public virtual partial TextTrack? GetTrackById(string id) =>
            string.IsNullOrEmpty(id) ? null : Items.Find(t => t.Id == id);

        /// <summary>The indexed getter.</summary>
        public virtual partial TextTrack this[uint index]
        {
            get
            {
                List<TextTrack> items = Items;
                return index < items.Count ? items[(int)index] : null!;
            }
        }

        // One change event for all the mode changes of a task.
        internal void ModeChanged()
        {
            if (_media?.State is { } shown)
            {
                shown.Host.CaptionsChanged(shown);
            }

            if (_changeQueued)
            {
                return;
            }

            _changeQueued = true;
            _media!.OwnerDocument!.QueueElementTask(() =>
            {
                _changeQueued = false;
                Fire.Simple(this, "change");
            });
        }
    }

    public partial class TextTrack
    {
        private TextTrackKind _kind = TextTrackKind.Subtitles;
        private string _label = string.Empty;
        private string _language = string.Empty;
        private TextTrackMode _mode = TextTrackMode.Disabled;
        private HTMLMediaElement? _addedTo;
        private List<TextTrackCue> _cues = [];
        private readonly List<TextTrackCue> _active = [];
        private TextTrackCueList? _cueList;
        private TextTrackCueList? _activeList;
        private long _order;

        internal HTMLTrackElement? Element { get; private set; }

        internal ushort LoadState { get; set; }

        // Counts loads, so the result of an earlier one is dropped.
        internal int Generation { get; set; }

        internal CancellationTokenSource? Fetch { get; set; }

        internal bool AutoSelectionDone { get; set; }

        // The media element whose list the track was last announced in.
        internal HTMLMediaElement? ListedBy { get; set; }

        internal IReadOnlyList<TextTrackCue> AllCues => _cues;

        private HTMLMediaElement? Media => Element is null ? _addedTo : Element.ParentNode as HTMLMediaElement;

        internal static TextTrack Of(HTMLTrackElement element) => new() { Element = element };

        internal static TextTrack Added(HTMLMediaElement media, TextTrackKind kind, string label, string language) =>
            new() { _addedTo = media, _kind = kind, _label = label, _language = language, _mode = TextTrackMode.Hidden, LoadState = HTMLTrackElement.Loaded };

        /// <summary><c>kind</c>.</summary>
        public virtual partial TextTrackKind Kind =>
            Element is null ? _kind : TextTrackKindExtensions.TryParse(Element.Kind, out TextTrackKind kind) ? kind : TextTrackKind.Metadata;

        /// <summary><c>label</c>.</summary>
        public virtual partial string Label => Element?.Label ?? _label;

        /// <summary><c>language</c>.</summary>
        public virtual partial string Language => Element?.Srclang ?? _language;

        /// <summary><c>id</c>: the track element's id.</summary>
        public virtual partial string Id => Element?.GetAttribute("id") ?? string.Empty;

        /// <summary><c>inBandMetadataTrackDispatchType</c>: empty, no track comes from a media resource.</summary>
        public virtual partial string InBandMetadataTrackDispatchType => string.Empty;

        /// <summary><c>mode</c>. A track element's file is fetched once its mode is not disabled.</summary>
        public virtual partial TextTrackMode Mode
        {
            get => _mode;
            set
            {
                if (value == _mode)
                {
                    return;
                }

                _mode = value;
                if (value == TextTrackMode.Disabled)
                {
                    foreach (TextTrackCue cue in _active)
                    {
                        cue.Active = false;
                    }

                    _active.Clear();
                }

                HTMLMediaElement? media = Media;
                media?.TextTracks.ModeChanged();
                if (value != TextTrackMode.Disabled)
                {
                    if (Element is { } element)
                    {
                        element.Ctx?.TextTracks?.Load(element);
                    }

                    media?.UpdateCues(normalPlayback: false);
                }
            }
        }

        /// <summary><c>cues</c>: null while the track is disabled.</summary>
        public virtual partial TextTrackCueList? Cues =>
            _mode == TextTrackMode.Disabled ? null : _cueList ??= TextTrackCueList.Of(() => _cues);

        /// <summary><c>activeCues</c>: null while the track is disabled.</summary>
        public virtual partial TextTrackCueList? ActiveCues =>
            _mode == TextTrackMode.Disabled ? null : _activeList ??= TextTrackCueList.Of(() => _active);

        /// <summary><c>addCue(cue)</c>.</summary>
        public virtual partial void AddCue(TextTrackCue cue)
        {
            ArgumentNullException.ThrowIfNull(cue);
            cue.Owner?.RemoveCue(cue);
            cue.Owner = this;
            cue.Order = _order++;
            Insert(cue);
            Changed();
        }

        /// <summary><c>removeCue(cue)</c>.</summary>
        public virtual partial void RemoveCue(TextTrackCue cue)
        {
            ArgumentNullException.ThrowIfNull(cue);
            if (cue.Owner != this)
            {
                throw WebErrors.Dom("The cue is not in this track.", "NotFoundError");
            }

            _cues.Remove(cue);
            _active.Remove(cue);
            cue.Owner = null;
            cue.Active = false;
        }

        // The cues of a loaded file, all at once: sorting once keeps a file in any order cheap.
        internal void SetCues(List<TextTrackCue> cues)
        {
            ClearCues();
            foreach (TextTrackCue cue in cues)
            {
                cue.Owner = this;
                cue.Order = _order++;
            }

            cues.Sort(Compare);
            _cues = cues;
        }

        internal void ClearCues()
        {
            foreach (TextTrackCue cue in _cues)
            {
                cue.Owner = null;
                cue.Active = false;
            }

            _cues.Clear();
            _active.Clear();
        }

        internal void Retime(TextTrackCue cue)
        {
            _cues.Remove(cue);
            Insert(cue);
            Changed();
        }

        internal void ListActive()
        {
            _active.Clear();
            _active.AddRange(_cues.FindAll(static c => c.Active));
        }

        private void Changed()
        {
            if (_mode != TextTrackMode.Disabled)
            {
                Media?.UpdateCues(normalPlayback: false);
            }
        }

        // Text track cue order: by start, then the longer first, then as added.
        private static int Compare(TextTrackCue a, TextTrackCue b) =>
            a.StartTime != b.StartTime ? a.StartTime.CompareTo(b.StartTime)
            : a.EndTime != b.EndTime ? b.EndTime.CompareTo(a.EndTime) : a.Order.CompareTo(b.Order);

        private void Insert(TextTrackCue cue)
        {
            int low = 0;
            int high = _cues.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (Compare(_cues[middle], cue) <= 0)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            _cues.Insert(low, cue);
        }
    }

    public partial class TextTrackCue
    {
        private string _id = string.Empty;
        private double _startTime;
        private double _endTime;
        private bool _pauseOnExit;

        internal TextTrack? Owner { get; set; }

        internal long Order { get; set; }

        internal bool Active { get; set; }

        /// <summary><c>track</c>.</summary>
        public virtual partial TextTrack? Track => Owner;

        /// <summary><c>id</c>.</summary>
        public virtual partial string Id { get => _id; set => _id = value ?? string.Empty; }

        /// <summary><c>startTime</c>.</summary>
        public virtual partial double StartTime
        {
            get => _startTime;
            set
            {
                _startTime = value;
                Owner?.Retime(this);
            }
        }

        /// <summary><c>endTime</c>.</summary>
        public virtual partial double EndTime
        {
            get => _endTime;
            set
            {
                if (double.IsNaN(value) || double.IsNegativeInfinity(value))
                {
                    throw WebErrors.TypeError("endTime must be a number or Infinity.");
                }

                _endTime = value;
                Owner?.Retime(this);
            }
        }

        /// <summary><c>pauseOnExit</c>.</summary>
        public virtual partial bool PauseOnExit { get => _pauseOnExit; set => _pauseOnExit = value; }
    }

    public partial class TextTrackCueList
    {
        private Func<List<TextTrackCue>> _source = null!;

        internal static TextTrackCueList Of(Func<List<TextTrackCue>> source) => new() { _source = source };

        /// <summary><c>length</c>.</summary>
        public virtual partial uint Length => (uint)_source().Count;

        /// <summary><c>getCueById(id)</c>.</summary>
        public virtual partial TextTrackCue? GetCueById(string id) =>
            string.IsNullOrEmpty(id) ? null : _source().Find(c => c.Id == id);

        /// <summary>The indexed getter.</summary>
        public virtual partial TextTrackCue this[uint index]
        {
            get
            {
                List<TextTrackCue> cues = _source();
                return index < cues.Count ? cues[(int)index] : null!;
            }
        }
    }

    // Loads the files of a document's track elements and reports the tracks its media elements gain and lose.
    internal sealed class TextTrackHost : MutationHooks
    {
        internal const long MaxFileBytes = 10L * 1024 * 1024;

        private readonly DomHost _host;

        internal TextTrackHost(DomHost host)
        {
            _host = host;
            host.Document.AddMutationHooks(this, "track");
            for (MutableNode n = host.Document.Root; !n.IsNull; n = DomHost.NextInTree(n, host.Document.Root))
            {
                if (IsTrack(n))
                {
                    InsertionSteps(n);
                }
            }
        }

        private static bool IsTrack(MutableNode n) => n.Namespace == ElementNamespace.Html && n.LocalName == "track";

        private static bool IsMedia(MutableNode n) => !n.IsNull && n.Namespace == ElementNamespace.Html && n.LocalName is "video" or "audio";

        public override void InsertionSteps(MutableNode inserted)
        {
            if (!IsTrack(inserted) || !IsMedia(inserted.Parent)
                || _host.Wrap(inserted) is not HTMLTrackElement element || element.ParentNode is not HTMLMediaElement media)
            {
                return;
            }

            // The steps run again for a track that moves along with its media element. One that was in a document without a browsing context
            // has not been fetched yet.
            if (element.Track.ListedBy == media)
            {
                _host.Loop?.QueueMicrotask(() => Load(element));
                return;
            }

            element.Track.ListedBy = media;
            media.TrackListEvent("addtrack", element.Track);
            _host.Loop?.QueueMicrotask(() =>
            {
                if (element.ParentNode == media)
                {
                    Select(media, element.Track);
                    Load(element);
                }
            });
        }

        // A clone's children are put in place without insertion steps.
        public override void CloningSteps(MutableNode copy, MutableNode source, bool subtree) => InsertionSteps(copy);

        public override void RemovingSteps(MutableNode removed, MutableNode oldParent)
        {
            if (IsTrack(removed) && IsMedia(oldParent) && removed.Parent != oldParent
                && _host.Wrap(removed) is HTMLTrackElement element && _host.Wrap(oldParent) is HTMLMediaElement media)
            {
                element.Track.ListedBy = null;
                media.TrackListEvent("removetrack", element.Track);
            }
        }

        public override void AttributeChangeSteps(MutableNode element, string localName, AttributeNamespace ns, string? oldValue, string? value)
        {
            if (ns != AttributeNamespace.None || localName != "src" || !IsTrack(element) || _host.Wrap(element) is not HTMLTrackElement track)
            {
                return;
            }

            TextTrack text = track.Track;
            text.Fetch?.Cancel();
            text.Generation++;
            text.ClearCues();
            text.LoadState = HTMLTrackElement.None;
            Load(track);
        }

        // Automatic text track selection: a track marked default is switched on, unless one of its kind is showing already.
        private static void Select(HTMLMediaElement media, TextTrack track)
        {
            if (track.AutoSelectionDone || track.Element is not { Default: true } || track.Mode != TextTrackMode.Disabled)
            {
                return;
            }

            track.AutoSelectionDone = true;
            TextTrackKind kind = track.Kind;
            if (kind is TextTrackKind.Chapters or TextTrackKind.Metadata)
            {
                track.Mode = TextTrackMode.Hidden;
                return;
            }

            bool captions = kind is TextTrackKind.Subtitles or TextTrackKind.Captions;
            if (!media.Tracks().Exists(t => t.Mode == TextTrackMode.Showing
                && (captions ? t.Kind is TextTrackKind.Subtitles or TextTrackKind.Captions : t.Kind == kind)))
            {
                track.Mode = TextTrackMode.Showing;
            }
        }

        // The track processing model: a track of a media element that is not disabled fetches its file, once per address.
        internal void Load(HTMLTrackElement element)
        {
            TextTrack track = element.Track;
            if (_host.Loop is not { } loop || !_host.Loads(element.MNode) || track.Mode == TextTrackMode.Disabled || track.LoadState != HTMLTrackElement.None
                || element.ParentNode is not HTMLMediaElement media)
            {
                return;
            }

            track.LoadState = HTMLTrackElement.Loading;
            int generation = ++track.Generation;

            // "Await a stable state": the rest of the running script may still set src and crossorigin.
            loop.QueueMicrotask(() =>
            {
                if (generation != track.Generation)
                {
                    return;
                }

                string? source = element.GetAttribute("src");
                Uri? url = string.IsNullOrEmpty(source) || !Uri.TryCreate(element.Src, UriKind.Absolute, out Uri? parsed) ? null : parsed;
                loop.BeginExternal();
                var cancel = new CancellationTokenSource();
                track.Fetch = cancel;
                FetchAsync(url, media.GetAttribute("crossorigin"), cancel.Token).ContinueWith(
                    t =>
                    {
                        List<WebVttCue>? cues = null;
                        if (t.IsCompletedSuccessfully)
                        {
                            cues = t.Result is { } bytes ? WebVttParser.Parse(System.Text.Encoding.UTF8.GetString(bytes)) : null;
                        }
                        else
                        {
                            _ = t.Exception;
                        }

                        loop.QueueTask(TaskSource.Networking, () => Loaded(element, generation, cues));
                        loop.EndExternal();
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.None,
                    TaskScheduler.Default);
            });
        }

        private static void Loaded(HTMLTrackElement element, int generation, List<WebVttCue>? cues)
        {
            TextTrack track = element.Track;
            if (generation != track.Generation)
            {
                return;
            }

            if (cues is null)
            {
                track.LoadState = HTMLTrackElement.Error;
                Fire.Simple(element, "error");
                return;
            }

            track.SetCues(cues.ConvertAll<TextTrackCue>(VTTCue.From));
            track.LoadState = HTMLTrackElement.Loaded;
            (element.ParentNode as HTMLMediaElement)?.UpdateCues(normalPlayback: false);
            Fire.Simple(element, "load");
        }

        // A potential-CORS request that stays on the document's origin unless the media element has crossorigin.
        private async Task<byte[]?> FetchAsync(Uri? url, string? crossOrigin, CancellationToken token)
        {
            if (url is null || (url.Scheme is "blob" or "data" && _host.Scripting?.PolicyRefuses(new ResourceRequest(url, ResourceKind.Media)) == true))
            {
                return null;
            }

            byte[]? bytes;
            if (url.Scheme == "data")
            {
                Url.UrlRecord? record = Url.UrlParser.Parse(url.AbsoluteUri, null);
                bytes = record is null ? null : global::RecursiveAI.OneWebRuntime.Fetch.DataUrl.Process(record)?.Body;
            }
            else if (url.Scheme == "blob")
            {
                bytes = _host.Scripting?.Environment.BlobUrls.Resolve(url.AbsoluteUri)?.Bytes_.Span.ToArray();
            }
            else
            {
                bytes = (await MediaFetch.ContentAsync(
                    _host.Seams.Resolver, url, _host.DocumentUrl, crossOrigin, MaxFileBytes, MaxFileBytes, ranges: false, onLoop: null, _host.Scripting?.ReferrerPolicy, token,
                    requireSameOrigin: crossOrigin is null, destination: "track").ConfigureAwait(false)).Bytes;
            }

            return bytes is { Length: <= (int)MaxFileBytes } ? bytes : null;
        }
    }
}

namespace RecursiveAI.OneWebRuntime.Webvtt
{
    public partial class VTTCue
    {
        private DirectionSetting _vertical = DirectionSetting.Empty;
        private bool _snapToLines = true;
        private Union<double, AutoKeyword> _line = new(AutoKeyword.Auto);
        private LineAlignSetting _lineAlign = LineAlignSetting.Start;
        private Union<double, AutoKeyword> _position = new(AutoKeyword.Auto);
        private PositionAlignSetting _positionAlign = PositionAlignSetting.Auto;
        private double _size = 100;
        private AlignSetting _align = AlignSetting.Center;
        private string _text = string.Empty;

        private partial void Construct(double startTime, double endTime, string text)
        {
            StartTime = startTime;
            EndTime = endTime;
            _text = text ?? string.Empty;
        }

        internal static VTTCue From(WebVttCue cue) => new(cue.Start, cue.End, cue.Text)
        {
            Id = cue.Id,
            _vertical = cue.Vertical,
            _snapToLines = cue.SnapToLines,
            _line = cue.Line is { } line ? new(line) : new(AutoKeyword.Auto),
            _lineAlign = cue.LineAlign,
            _position = cue.Position is { } position ? new(position) : new(AutoKeyword.Auto),
            _positionAlign = cue.PositionAlign,
            _size = cue.Size,
            _align = cue.Align,
        };

        /// <summary><c>vertical</c>.</summary>
        public virtual partial DirectionSetting Vertical { get => _vertical; set => _vertical = value; }

        /// <summary><c>snapToLines</c>.</summary>
        public virtual partial bool SnapToLines { get => _snapToLines; set => _snapToLines = value; }

        /// <summary><c>line</c>.</summary>
        public virtual partial Union<double, AutoKeyword> Line { get => _line; set => _line = value; }

        /// <summary><c>lineAlign</c>.</summary>
        public virtual partial LineAlignSetting LineAlign { get => _lineAlign; set => _lineAlign = value; }

        /// <summary><c>position</c>: <c>auto</c> or 0 to 100.</summary>
        public virtual partial Union<double, AutoKeyword> Position
        {
            get => _position;
            set
            {
                if (value.Value is double number && !(number >= 0 && number <= 100))
                {
                    throw WebErrors.Dom("position must be between 0 and 100.", "IndexSizeError");
                }

                _position = value;
            }
        }

        /// <summary><c>positionAlign</c>.</summary>
        public virtual partial PositionAlignSetting PositionAlign { get => _positionAlign; set => _positionAlign = value; }

        /// <summary><c>size</c>: 0 to 100.</summary>
        public virtual partial double Size
        {
            get => _size;
            set
            {
                if (!(value >= 0 && value <= 100))
                {
                    throw WebErrors.Dom("size must be between 0 and 100.", "IndexSizeError");
                }

                _size = value;
            }
        }

        /// <summary><c>align</c>.</summary>
        public virtual partial AlignSetting Align { get => _align; set => _align = value; }

        /// <summary><c>text</c>: the cue's text, with its markup.</summary>
        public virtual partial string Text { get => _text; set => _text = value ?? string.Empty; }
    }
}
