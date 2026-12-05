using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Animations;

/// <summary>
/// The animation side of one document: the document timeline, the script objects that stand over the animation model's handles, and the
/// "update animations and send events" step (HTML §8.1.7.3; Web Animations 1 §4.4.18). Made when script or C# first asks for an animation;
/// a document that never does pays nothing. Event-loop thread only.
/// </summary>
internal sealed class AnimationHost
{
    private readonly DomHost _host;
    private readonly ConditionalWeakTable<AnimationHandle, Animation> _objects = new();
    private readonly Dictionary<double, DocumentTimeline> _timelines = [];
    private readonly List<(AnimationNotification Notification, Animation Animation)> _events = [];
    private bool _microtaskQueued;

    internal AnimationHost(DomHost host) => _host = host;

    internal DomHost Host => _host;

    /// <summary>The animation model of the document's layout, or null when the host has none.</summary>
    internal IAnimationLayout? Layout => _host.Services.Provider as IAnimationLayout;

    /// <summary><c>document.timeline</c>.</summary>
    internal DocumentTimeline Timeline => TimelineFor(0);

    /// <summary>The timeline that began at <paramref name="origin"/> milliseconds on the document clock; 0 is <c>document.timeline</c>.</summary>
    internal DocumentTimeline TimelineFor(double origin)
    {
        if (!_timelines.TryGetValue(origin, out DocumentTimeline? t))
        {
            _timelines[origin] = t = DocumentTimeline.Make(this, origin);
        }
        return t;
    }

    /// <summary>The one script object of a handle: an <see cref="Animation"/>, <see cref="CSSAnimation"/> or <see cref="CSSTransition"/> by origin.</summary>
    internal Animation Wrap(AnimationHandle handle)
    {
        if (!_objects.TryGetValue(handle, out Animation? a))
        {
            a = handle.Origin switch
            {
                AnimationOriginKind.CssAnimation => CSSAnimation.MakeCss(),
                AnimationOriginKind.CssTransition => CSSTransition.MakeCss(),
                _ => Animation.Make(),
            };
            a.Attach(this, handle);
            _objects.Add(handle, a);
        }
        return a;
    }

    /// <summary>Records that a script-made <see cref="Animation"/> now has a handle.</summary>
    internal void Register(AnimationHandle handle, Animation animation) => _objects.AddOrUpdate(handle, animation);

    /// <summary>
    /// After an operation that changed an animation: asks for a frame (the model moves on the host clock) and settles promises at the end
    /// of the task, in a microtask (Web Animations 1 §4.4.12 "queue a microtask to run finish notification steps").
    /// </summary>
    internal void Changed()
    {
        _host.Services.RequestFrame();
        if (!_microtaskQueued && _host.Loop is { } loop)
        {
            _microtaskQueued = true;
            loop.QueueMicrotask(() =>
            {
                _microtaskQueued = false;
                Pump();
            });
        }
    }

    /// <summary>
    /// Takes the model's notifications: promises settle now; <c>finish</c>, <c>cancel</c> and <c>remove</c> events wait for the next
    /// "update animations and send events" step (§4.4.18: they go into the pending animation event queue).
    /// </summary>
    internal void Pump()
    {
        if (Layout is not { } layout)
        {
            return;
        }
        while (layout.TryDequeueNotification(out AnimationNotification n))
        {
            Animation a = Wrap(n.Animation);
            switch (n.Kind)
            {
                case AnimationNotificationKind.Ready:
                    a.SettleReady(rejected: false);
                    break;
                case AnimationNotificationKind.ReadyRejected:
                    a.SettleReady(rejected: true);
                    break;
                case AnimationNotificationKind.Finish:
                    a.SettleFinished(rejected: false);
                    _events.Add((n, a));
                    break;
                case AnimationNotificationKind.Cancel:
                    a.SettleFinished(rejected: true);
                    _events.Add((n, a));
                    break;
                default:
                    _events.Add((n, a));
                    break;
            }
        }
    }

    /// <summary>The step: moves the model to the frame, settles promises and sends the queued events, ordered by the time they were scheduled for (§4.4.18.1).</summary>
    /// <param name="timestamp">The frame's time.</param>
    internal void RunStep(double timestamp)
    {
        Layout?.Advance(timestamp);
        Pump();
        // Web Animations 1 section 4.4.18 "update animations and send events" runs at every rendering opportunity while an animation is running
        // or pending: ask for the next one, so an animation finishes on a host that draws only when the document changes.
        if (Layout is { } layout)
        {
            foreach (AnimationHandle h in layout.GetAnimations(null, true))
            {
                if (h.PlayState == AnimationPlayState.Running)
                {
                    _host.Services.RequestFrame();
                    break;
                }
            }
        }
        if (_events.Count == 0)
        {
            return;
        }
        var due = _events.ToArray();
        _events.Clear();
        foreach (var (n, a) in due)
        {
            string type = n.Kind switch { AnimationNotificationKind.Finish => "finish", AnimationNotificationKind.Cancel => "cancel", _ => "remove" };
            a.DispatchEvent(new AnimationPlaybackEvent(type, new AnimationPlaybackEventInit
            {
                CurrentTime = double.IsNaN(n.CurrentTime) ? null : n.CurrentTime,
                TimelineTime = double.IsNaN(n.TimelineTime) ? null : n.TimelineTime,
            }));
        }
    }
}
