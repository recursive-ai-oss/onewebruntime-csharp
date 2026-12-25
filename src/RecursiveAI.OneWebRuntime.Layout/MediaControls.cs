using System;
using System.Collections.Generic;
using OneRender.Interaction;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Node = RecursiveAI.OneHtml.Node;

namespace RecursiveAI.OneWebRuntime.Layout;

// The renderer's built-in media controls (play, timeline, volume, ...) over the web platform's media elements. The renderer keeps a media
// element of its own to draw them: it is given a "player" that stands for the platform's element, is told what the element says, and
// passes on what the person does with the controls. The media events the renderer raises for its own element are stopped by the runtime.
internal sealed class MediaControls(InteractivePage page, DomHost document) : IMediaHost
{
    private readonly Dictionary<HTMLMediaElement, Player> _players = [];

    // True while the renderer's element is told what the platform's says: what it asks of its player then is not a person's doing.
    private bool _pushing;

    public MediaCanPlay CanPlayType(string type) => MediaCanPlay.Maybe;

    // The speed menu is the only entry offered; a page's controlsList can take it away.
    public MediaHostFeatures Features
    {
        get
        {
            foreach (HTMLMediaElement element in _players.Keys)
            {
                if (element.GetAttribute("controlslist")?.Contains("noplaybackrate", StringComparison.OrdinalIgnoreCase) != true)
                {
                    return MediaHostFeatures.PlaybackRate;
                }
            }

            return MediaHostFeatures.None;
        }
    }

    public IMediaPlayer? Open(MediaPlayerRequest request)
    {
        if (document.Wrap(page.MutableNodeOf(request.Element)) is not HTMLMediaElement element)
        {
            return null;
        }

        var player = new Player(this, element, request.Sink);
        _players[element] = player;
        element.OwnerDocument?.QueueElementTask(() => Push(element));
        return player;
    }

    // Brings the renderer's element up to the platform's.
    public void Push(HTMLMediaElement element)
    {
        if (_pushing || element.MNode.IsStale)
        {
            return;
        }

        _pushing = true;
        try
        {
            Node node = page.NodeOfEventNode(element.MNode);
            if (node.IsNull || page.GetMedia(node) is not { } view || !_players.TryGetValue(element, out Player? player))
            {
                return;
            }

            player.Live = true;
            Tell(element, view, player.Sink);
        }
        finally
        {
            _pushing = false;
        }
    }

    private static void Tell(HTMLMediaElement element, HtmlMediaElement view, MediaSink sink)
    {
        if (element.Error is { } error)
        {
            sink.Failed((MediaErrorCode)error.Code);
            return;
        }

        int ready = element.ReadyState;
        if (ready > 0)
        {
            var video = element as HTMLVideoElement;
            sink.Metadata(element.Duration, (int)(video?.VideoWidth ?? 0), (int)(video?.VideoHeight ?? 0));
            sink.Ready((OneRender.Interaction.MediaReadyState)ready);
        }
        else if (element.NetworkState == 1)
        {
            // preload=none: nothing is known yet, and play must still work.
            sink.Metadata(double.NaN, 0, 0);
        }

        bool full = element is HTMLVideoElement && element.OwnerDocument?.FullscreenElements.Contains(element) == true;
        if (view.Fullscreen != full)
        {
            sink.FullscreenChanged(full);
        }

        view.Volume = element.Volume;
        view.Muted = element.Muted;
        view.PlaybackRate = element.PlaybackRate;
        if (element.Paused != view.Paused)
        {
            if (element.Paused)
            {
                view.Pause();
            }
            else
            {
                view.Play();
            }
        }

        if (ready == 0)
        {
            return;
        }

        TimeRanges buffered = element.Buffered;
        var ranges = new OneRender.Interaction.MediaTimeRange[buffered.Length];
        for (uint i = 0; i < ranges.Length; i++)
        {
            ranges[i] = new(buffered.Start(i), buffered.End(i));
        }

        sink.Buffered(ranges);
        double time = element.CurrentTime;
        if (element.Seeking || (view.Ended && !element.Ended))
        {
            view.CurrentTime = time;
        }

        if (!element.Seeking)
        {
            if (view.Seeking)
            {
                sink.Seeked();
            }

            sink.Time(time);
            if (element.Ended && !view.Ended)
            {
                sink.Ended();
            }
        }
    }

    private sealed class Player(MediaControls host, HTMLMediaElement element, MediaSink sink) : IMediaPlayer
    {
        public MediaSink Sink => sink;

        // False until the renderer's element has heard the platform's once: until then it only says what it starts with.
        public bool Live { get; set; }

        public void Play() => Ask(static (e, _) => Observe(e.Play()), 0);

        public void Pause() => Ask(static (e, _) => e.Pause(), 0);

        public void Seek(double seconds) => Ask(static (e, value) => e.CurrentTime = value, seconds);

        public void SetVolume(double volume) => Ask(static (e, value) => e.Volume = value, volume);

        public void SetMuted(bool muted) => Ask(static (e, value) => e.Muted = value != 0, muted ? 1 : 0);

        public void SetPlaybackRate(double rate) => Ask(static (e, value) => e.PlaybackRate = value, rate);

        public void Dispose()
        {
            if (host._players.TryGetValue(element, out Player? current) && current == this)
            {
                _ = host._players.Remove(element);
            }
        }

        // The element is asked in a task of its own, not inside the input event the renderer is handling.
        private void Ask(Action<HTMLMediaElement, double> command, double value)
        {
            if (!Live || host._pushing)
            {
                return;
            }

            element.OwnerDocument?.QueueElementTask(() =>
            {
                command(element, value);
                host.Push(element);
            });
        }

        // A refused play() leaves the element paused, which the controls are told.
        private static void Observe(System.Threading.Tasks.Task play) =>
            _ = play.ContinueWith(static t => t.Exception, System.Threading.CancellationToken.None, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted, System.Threading.Tasks.TaskScheduler.Default);
    }
}
