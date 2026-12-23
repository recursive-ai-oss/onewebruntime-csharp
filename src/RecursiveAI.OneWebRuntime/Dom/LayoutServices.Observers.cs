using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Observers;

namespace RecursiveAI.OneWebRuntime.Dom;

internal sealed partial class LayoutServices
{
    private bool _notifyQueued;

    // ---- Resize Observer §3.4 ----

    private static (double Width, double Height) SizeOf(ILayoutProvider p, ResizeObservation o)
    {
        if (!o.Target.MNode.IsConnected || !p.TryGetResizeObservation(o.Target.MNode, out LayoutResizeObservation m))
        {
            return (0, 0);
        }
        return o.Box switch
        {
            ResizeObserverBoxOptions.BorderBox => (m.BorderWidth, m.BorderHeight),
            ResizeObserverBoxOptions.DevicePixelContentBox => (m.DeviceContentWidth, m.DeviceContentHeight),
            _ => (m.ContentWidth, m.ContentHeight),
        };
    }

    // Resize Observer §3.4 "gather active resize observations at depth": an observation whose size changed and whose target is deeper than
    // the depth already delivered is active; one that changed but is not deeper is skipped, to be reported by the loop error.
    private void GatherActiveResizeObservations(ILayoutProvider p, int depth)
    {
        foreach (ResizeObserver observer in ResizeObservers)
        {
            observer.ActiveTargets.Clear();
            observer.SkippedTargets.Clear();
            foreach (ResizeObservation o in observer.Observations)
            {
                if (!ReferenceEquals(o.Services, this))
                {
                    continue;
                }
                (double w, double h) = SizeOf(p, o);
                if (w == o.LastWidth && h == o.LastHeight)
                {
                    continue;
                }
                if (Depth(o.Target.MNode) > depth)
                {
                    observer.ActiveTargets.Add(o);
                }
                else
                {
                    observer.SkippedTargets.Add(o);
                }
            }
        }
    }

    private bool HasActiveResizeObservations()
    {
        foreach (ResizeObserver observer in ResizeObservers)
        {
            if (observer.ActiveTargets.Count > 0)
            {
                return true;
            }
        }
        return false;
    }

    private bool HasSkippedResizeObservations()
    {
        foreach (ResizeObserver observer in ResizeObservers)
        {
            if (observer.SkippedTargets.Count > 0)
            {
                return true;
            }
        }
        return false;
    }

    // Resize Observer §3.4 "broadcast active resize observations": delivers each observer's active targets, records the reported sizes, and
    // returns the depth of the shallowest target delivered, so the next gather takes only deeper ones.
    private int BroadcastActiveResizeObservations(ILayoutProvider p)
    {
        int shallowest = int.MaxValue;
        foreach (ResizeObserver observer in ResizeObservers.ToArray())
        {
            if (observer.ActiveTargets.Count == 0)
            {
                continue;
            }
            var entries = new List<ResizeObserverEntry>(observer.ActiveTargets.Count);
            foreach (ResizeObservation o in observer.ActiveTargets)
            {
                entries.Add(MakeEntry(p, o));
                (o.LastWidth, o.LastHeight) = SizeOf(p, o);
                shallowest = Math.Min(shallowest, Depth(o.Target.MNode));
            }
            observer.ActiveTargets.Clear();
            observer.SkippedTargets.Clear();
            try
            {
                observer.Callback(entries, observer);
            }
            catch (Exception e)
            {
                _host.Loop?.ReportException(ErrorReport.FromException(e));
            }
        }
        return shallowest;
    }

    private static ResizeObserverEntry MakeEntry(ILayoutProvider p, ResizeObservation o)
    {
        LayoutResizeObservation m = default;
        if (o.Target.MNode.IsConnected)
        {
            p.TryGetResizeObservation(o.Target.MNode, out m);
        }
        return new ResizeObserverEntry(
            o.Target,
            new DOMRectReadOnly(m.ContentLeft, m.ContentTop, m.ContentWidth, m.ContentHeight),
            new ResizeObserverSize(m.BorderWidth, m.BorderHeight),
            new ResizeObserverSize(m.ContentWidth, m.ContentHeight),
            new ResizeObserverSize(m.DeviceContentWidth, m.DeviceContentHeight));
    }

    // HTML §8.1.7.3 "recalculate styles and update layout", then "broadcast active resize observations" until nothing is active (Resize
    // Observer §3.4, the step of update the rendering). Observations whose target is not deeper than what was just delivered wait for the
    // next update, and the loop error says so.
    private void RunResizeObserverSteps()
    {
        if (RenderingProvider is not { } p)
        {
            return;
        }
        p.UpdateStyleAndLayout();
        if (ResizeObservers.Count > 0)
        {
            int depth = 0;
            GatherActiveResizeObservations(p, depth);
            while (HasActiveResizeObservations())
            {
                depth = BroadcastActiveResizeObservations(p);
                p.UpdateStyleAndLayout();
                GatherActiveResizeObservations(p, depth);
            }
            if (HasSkippedResizeObservations())
            {
                // Resize Observer §3.4 "deliver resize loop error notification": an ErrorEvent at the window, no script location.
                ReportError("ResizeObserver loop completed with undelivered notifications.");
                // The skipped observations are active again at the next update.
                RequestFrame();
            }
        }
        RecordVersion();
    }

    // ---- Intersection Observer §3.2 ----

    // Intersection Observer §3.2.7 "update intersection observations steps" for one target: compute the intersection (the layout engine
    // clips along the containing block chain, grows the root by rootMargin and clipping ancestors by scrollMargin), and queue an entry when
    // the threshold index or isIntersecting differs from the last one queued.
    private static void UpdateIntersection(ILayoutProvider p, IntersectionObserver observer, IntersectionObservation obs, double time)
    {
        MutableNode target = obs.Target.MNode;
        LayoutIntersection r = default;
        bool known = target.IsConnected;
        if (known)
        {
            MutableNode rootNode = observer.RootElement?.MNode ?? default;
            LayoutMargins rootMargin = observer.RootMarginSet.ToLayout();
            LayoutMargins scrollMargin = observer.ScrollMarginSet.ToLayout();
            p.ComputeIntersection(target, rootNode, in rootMargin, in scrollMargin, out r);
        }
        bool isIntersecting = r.IsIntersecting;
        double ratio = r.IntersectionRatio;
        int index = 0;
        if (isIntersecting)
        {
            double[] thresholds = observer.ThresholdValues;
            while (index < thresholds.Length && thresholds[index] <= ratio)
            {
                index++;
            }
        }
        if (index != obs.PreviousThresholdIndex || isIntersecting != obs.PreviousIsIntersecting)
        {
            observer.Queue.Add(new IntersectionObserverEntry(time, r.HasRootBounds ? r.RootBounds : null, r.TargetRect, r.IntersectionRect, isIntersecting, ratio, obs.Target));
            obs.PreviousThresholdIndex = index;
            obs.PreviousIsIntersecting = isIntersecting;
        }
    }

    // HTML §8.1.7.3 "run the update intersection observations steps", then queue the task that notifies (Intersection Observer §3.2.7).
    private void RunIntersectionSteps(double timestamp)
    {
        if (RenderingProvider is not { } p)
        {
            return;
        }
        p.UpdateStyleAndLayout();
        bool queued = false;
        foreach (IntersectionObserver observer in IntersectionObservers.ToArray())
        {
            foreach (IntersectionObservation obs in observer.Observations.ToArray())
            {
                if (ReferenceEquals(obs.Target.Ctx.Services, this))
                {
                    UpdateIntersection(p, observer, obs, timestamp);
                }
            }
            queued |= observer.Queue.Count > 0;
        }
        if (queued && !_notifyQueued && _host.Loop is { } loop)
        {
            _notifyQueued = true;
            loop.QueueTask(TaskSource.Miscellaneous, NotifyIntersectionObservers);
        }
        RecordVersion();
    }

    // Intersection Observer §3.2.8 "notify intersection observers".
    private void NotifyIntersectionObservers()
    {
        _notifyQueued = false;
        foreach (IntersectionObserver observer in IntersectionObservers.ToArray())
        {
            if (observer.Queue.Count == 0)
            {
                continue;
            }
            IReadOnlyList<IntersectionObserverEntry> entries = observer.TakeRecords();
            try
            {
                observer.Callback(entries, observer);
            }
            catch (Exception e)
            {
                _host.Loop?.ReportException(ErrorReport.FromException(e));
            }
        }
    }
}
