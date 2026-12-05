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
        if (!o.Target.MNode.IsConnected || !p.TryGetBoxMetrics(o.Target.MNode, out BoxMetrics m))
        {
            return (0, 0);
        }
        return o.Box switch
        {
            ResizeObserverBoxOptions.BorderBox => (m.BorderWidth, m.BorderHeight),
            ResizeObserverBoxOptions.DevicePixelContentBox => (Math.Round(m.ContentWidth * p.DevicePixelRatio), Math.Round(m.ContentHeight * p.DevicePixelRatio)),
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
        BoxMetrics m = default;
        if (o.Target.MNode.IsConnected)
        {
            p.TryGetBoxMetrics(o.Target.MNode, out m);
        }
        double dpr = p.DevicePixelRatio;
        return new ResizeObserverEntry(
            o.Target,
            new DOMRectReadOnly(m.PaddingLeft, m.PaddingTop, m.ContentWidth, m.ContentHeight),
            new ResizeObserverSize(m.BorderWidth, m.BorderHeight),
            new ResizeObserverSize(m.ContentWidth, m.ContentHeight),
            new ResizeObserverSize(Math.Round(m.ContentWidth * dpr), Math.Round(m.ContentHeight * dpr)));
    }

    // HTML §8.1.7.3 "recalculate styles and update layout", then "broadcast active resize observations" until nothing is active (Resize
    // Observer §3.4, the step of update the rendering). Observations whose target is not deeper than what was just delivered wait for the
    // next update, and the loop error says so.
    private void RunResizeObserverSteps()
    {
        if (_provider is not { } p)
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

    private static MutableNode FlatParent(MutableNode n)
    {
        MutableNode parent = n.Parent;
        return parent.IsNull && n.IsShadowRoot ? n.Host : parent;
    }

    // The intersection of two rectangles, which is a rectangle even when it has no area as long as the two touch (Intersection Observer
    // §3.2.9 "compute the intersection": edge-adjacent rectangles intersect).
    private static bool Intersect(LayoutRect a, LayoutRect b, out LayoutRect result)
    {
        double left = Math.Max(a.X, b.X);
        double top = Math.Max(a.Y, b.Y);
        double right = Math.Min(a.Right, b.Right);
        double bottom = Math.Min(a.Bottom, b.Bottom);
        if (left > right || top > bottom)
        {
            result = default;
            return false;
        }
        result = new LayoutRect(left, top, right - left, bottom - top);
        return true;
    }

    // Intersection Observer §3.2.9: the root intersection rectangle. The implicit root is the viewport; an element root that clips its
    // overflow gives its content area, otherwise its border box. rootMargin grows it.
    private static bool TryRootRect(ILayoutProvider p, IntersectionObserver observer, out LayoutRect rect)
    {
        Element? root = observer.RootElement;
        if (root is null)
        {
            rect = observer.RootMarginSet.Expand(new LayoutRect(0, 0, p.ViewportWidth, p.ViewportHeight));
            return true;
        }
        rect = default;
        MutableNode node = root.MNode;
        if (!node.IsConnected || !p.HasBox(node))
        {
            return false;
        }
        LayoutRect border = p.GetBoundingClientRect(node);
        if (p.TryGetClip(node, out _) && p.TryGetBoxMetrics(node, out BoxMetrics m))
        {
            border = border.Inflate(-(m.BorderLeft + m.PaddingLeft), -(m.BorderTop + m.PaddingTop), -(m.BorderRight + m.PaddingRight), -(m.BorderBottom + m.PaddingBottom));
        }
        rect = observer.RootMarginSet.Expand(border);
        return true;
    }

    // Intersection Observer §3.2.7 "update intersection observations steps" for one target: compute the intersection, and queue an entry
    // when the threshold index or isIntersecting differs from the last one queued.
    private static void UpdateIntersection(ILayoutProvider p, IntersectionObserver observer, IntersectionObservation obs, double time)
    {
        MutableNode target = obs.Target.MNode;
        LayoutRect targetRect = default;
        LayoutRect intersection = default;
        bool isIntersecting = false;
        bool rootUsable = TryRootRect(p, observer, out LayoutRect rootRect);
        if (rootUsable && target.IsConnected && p.HasBox(target))
        {
            targetRect = p.GetBoundingClientRect(target);
            MutableNode rootNode = observer.RootElement?.MNode ?? default;
            LayoutRect current = targetRect;
            bool reachedRoot = rootNode.IsNull;
            bool disjoint = false;
            for (MutableNode a = FlatParent(target); !a.IsNull; a = FlatParent(a))
            {
                if (!rootNode.IsNull && a == rootNode)
                {
                    reachedRoot = true;
                    break;
                }
                if (a.Kind == NodeKind.Element && p.TryGetClip(a, out LayoutRect clip) && !Intersect(current, observer.ScrollMarginSet.Expand(clip), out current))
                {
                    disjoint = true;
                    break;
                }
            }
            if (reachedRoot && !disjoint && Intersect(current, rootRect, out LayoutRect final))
            {
                isIntersecting = true;
                intersection = final;
            }
        }
        double targetArea = targetRect.Area;
        double ratio = targetArea > 0 ? Math.Clamp(intersection.Area / targetArea, 0, 1) : (isIntersecting ? 1 : 0);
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
            observer.Queue.Add(new IntersectionObserverEntry(time, rootUsable ? rootRect : null, targetRect, intersection, isIntersecting, ratio, obs.Target));
            obs.PreviousThresholdIndex = index;
            obs.PreviousIsIntersecting = isIntersecting;
        }
    }

    // HTML §8.1.7.3 "run the update intersection observations steps", then queue the task that notifies (Intersection Observer §3.2.7).
    private void RunIntersectionSteps(double timestamp)
    {
        if (_provider is not { } p)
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
