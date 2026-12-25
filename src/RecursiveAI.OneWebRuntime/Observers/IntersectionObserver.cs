using System;
using System.Collections.Generic;
using System.Globalization;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Host;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Observers;

/// <summary>One observed target of an <see cref="IntersectionObserver"/>, with the state the next update compares against (Intersection Observer §3.2.5).</summary>
internal sealed class IntersectionObservation(Element target)
{
    public Element Target { get; } = target;

    public int PreviousThresholdIndex { get; set; } = -1;

    public bool PreviousIsIntersecting { get; set; }
}

/// <summary>A parsed <c>rootMargin</c> or <c>scrollMargin</c>: four values in top, right, bottom, left order, each a pixel length or a percentage.</summary>
internal readonly struct MarginSet
{
    private readonly double[] _values;
    private readonly bool[] _percent;

    private MarginSet(double[] values, bool[] percent)
    {
        _values = values;
        _percent = percent;
    }

    public static MarginSet Zero { get; } = new([0, 0, 0, 0], [false, false, false, false]);

    /// <summary>Parses one to four <c>px</c> or <c>%</c> values with the CSS margin shorthand rules (Intersection Observer §3.2.1 "parse a margin").</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> for anything else.</exception>
    public static MarginSet Parse(string text, string what)
    {
        string[] parts = text.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            parts = ["0px"];
        }
        if (parts.Length > 4)
        {
            throw new DomException(what + " must be specified in pixels or percent.", "SyntaxError");
        }
        var v = new double[parts.Length];
        var pct = new bool[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i];
            bool percent = p.EndsWith('%');
            string number;
            if (percent)
            {
                number = p[..^1];
            }
            else if (p.EndsWith("px", StringComparison.Ordinal))
            {
                number = p[..^2];
            }
            else
            {
                throw new DomException(what + " must be specified in pixels or percent.", "SyntaxError");
            }
            if (!double.TryParse(number, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d))
            {
                throw new DomException(what + " must be specified in pixels or percent.", "SyntaxError");
            }
            v[i] = d;
            pct[i] = percent;
        }
        // The shorthand: one value for all, two for vertical and horizontal, three for top, horizontal and bottom.
        int[] map = parts.Length switch { 1 => [0, 0, 0, 0], 2 => [0, 1, 0, 1], 3 => [0, 1, 2, 1], _ => [0, 1, 2, 3] };
        var values = new double[4];
        var percents = new bool[4];
        for (int i = 0; i < 4; i++)
        {
            values[i] = v[map[i]];
            percents[i] = pct[map[i]];
        }
        return new MarginSet(values, percents);
    }

    /// <summary>The serialization the <c>rootMargin</c> attribute returns: four values.</summary>
    public override string ToString()
    {
        if (_values is null)
        {
            return "0px 0px 0px 0px";
        }
        var parts = new string[4];
        for (int i = 0; i < 4; i++)
        {
            parts[i] = _values[i].ToString(CultureInfo.InvariantCulture) + (_percent[i] ? "%" : "px");
        }
        return string.Join(' ', parts);
    }

    /// <summary>The margins as the layout seam takes them.</summary>
    public LayoutMargins ToLayout() => _values is null
        ? default
        : new LayoutMargins(new(_values[0], _percent[0]), new(_values[1], _percent[1]), new(_values[2], _percent[2]), new(_values[3], _percent[3]));

    /// <summary>Grows a rectangle by the margins; percentages are of the rectangle's own width (left and right) or height (top and bottom).</summary>
    public LayoutRect Expand(LayoutRect r)
    {
        if (_values is null)
        {
            return r;
        }
        double top = _percent[0] ? _values[0] / 100 * r.Height : _values[0];
        double right = _percent[1] ? _values[1] / 100 * r.Width : _values[1];
        double bottom = _percent[2] ? _values[2] / 100 * r.Height : _values[2];
        double left = _percent[3] ? _values[3] / 100 * r.Width : _values[3];
        return r.Inflate(left, top, right, bottom);
    }
}

/// <summary>
/// Intersection Observer §3.2: reports how much of an element is visible inside a root (the viewport, or an element). Intersections are
/// computed in the rendering update after resize observations (HTML §8.1.7.3) and delivered by a task. Clipping is by the ancestors
/// that clip their overflow, taken along the DOM (flat tree) ancestor chain. <c>delay</c> and <c>trackVisibility</c> are stored; visibility
/// is not tracked, so <c>isVisible</c> is false.
/// </summary>
public partial class IntersectionObserver
{
    private IntersectionObserverCallback _callback = null!;
    private Union<Element, Document>? _root;
    private MarginSet _rootMargin = MarginSet.Zero;
    private MarginSet _scrollMargin = MarginSet.Zero;
    private double[] _thresholds = [0];
    private int _delay;
    private bool _trackVisibility;
    private readonly List<IntersectionObserverEntry> _queue = [];

    internal List<IntersectionObservation> Observations { get; } = [];

    internal IntersectionObserverCallback Callback => _callback;

    internal MarginSet RootMarginSet => _rootMargin;

    internal MarginSet ScrollMarginSet => _scrollMargin;

    internal double[] ThresholdValues => _thresholds;

    internal Element? RootElement => _root is { } r && r.Is1 ? r.As1() : null;

    internal List<IntersectionObserverEntry> Queue => _queue;

    /// <summary>
    /// Implements the constructor (Intersection Observer §3.2.2): validates the options.
    /// </summary>
    /// <exception cref="DomException"><c>SyntaxError</c> for a <c>rootMargin</c> or <c>scrollMargin</c> that is not one to four pixel or percentage values.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The platform's RangeError: a threshold outside 0 to 1.</exception>
    /// <exception cref="ArgumentException">The platform's TypeError: <c>trackVisibility</c> with a <c>delay</c> under 100.</exception>
    private partial void Construct(IntersectionObserverCallback callback, IntersectionObserverInit? options)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _callback = callback;
        IntersectionObserverInit o = options ?? new IntersectionObserverInit();
        _root = o.Root;
        _rootMargin = MarginSet.Parse(o.RootMargin, "rootMargin");
        _scrollMargin = MarginSet.Parse(o.ScrollMargin, "scrollMargin");
        var list = new List<double>();
        if (o.Threshold.Is1)
        {
            list.Add(o.Threshold.As1());
        }
        else
        {
            list.AddRange(o.Threshold.As2());
        }
        foreach (double t in list)
        {
            if (double.IsNaN(t) || t < 0 || t > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(options), t, "Threshold values must be numbers between 0 and 1.");
            }
        }
        if (list.Count == 0)
        {
            list.Add(0);
        }
        list.Sort();
        _thresholds = [.. list];
        if (o.TrackVisibility && o.Delay < 100)
        {
            throw new ArgumentException("To enable trackVisibility option, you must also use a delay of at least 100.", nameof(options));
        }
        _delay = o.Delay;
        _trackVisibility = o.TrackVisibility;
    }

    /// <summary>Implements <c>root</c>: the explicit root, or null for the implicit root (the viewport).</summary>
    public virtual partial Union<Element, Document>? Root => _root;

    /// <summary>Implements <c>rootMargin</c>: four values, <c>0px 0px 0px 0px</c> when none was given.</summary>
    public virtual partial string RootMargin => _rootMargin.ToString();

    /// <summary>Implements <c>scrollMargin</c>.</summary>
    public virtual partial string ScrollMargin => _scrollMargin.ToString();

    /// <summary>Implements <c>thresholds</c>: sorted ascending; <c>[0]</c> when none was given.</summary>
    public virtual partial IReadOnlyList<double> Thresholds => _thresholds;

    /// <summary>Implements <c>delay</c>.</summary>
    public virtual partial int Delay => _delay;

    /// <summary>Implements <c>trackVisibility</c>.</summary>
    public virtual partial bool TrackVisibility => _trackVisibility;

    /// <summary>Implements <c>observe(target)</c>: starts observing; nothing happens when the element is already observed. The first update reports the element's state.</summary>
    public virtual partial void Observe(Element target)
    {
        ArgumentNullException.ThrowIfNull(target);
        foreach (IntersectionObservation o in Observations)
        {
            if (ReferenceEquals(o.Target, target))
            {
                return;
            }
        }
        Observations.Add(new IntersectionObservation(target));
        LayoutServices services = target.Ctx.Services;
        services.IntersectionTargetsAdded++;
        if (!services.IntersectionObservers.Contains(this))
        {
            services.IntersectionObservers.Add(this);
        }
        services.EnsureSteps();
        services.RequestFrame();
    }

    /// <summary>Implements <c>unobserve(target)</c>.</summary>
    public virtual partial void Unobserve(Element target)
    {
        ArgumentNullException.ThrowIfNull(target);
        for (int i = Observations.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(Observations[i].Target, target))
            {
                Observations.RemoveAt(i);
            }
        }
        _queue.RemoveAll(e => ReferenceEquals(e.Target, target));
        if (Observations.Count == 0)
        {
            target.Ctx.Services.IntersectionObservers.Remove(this);
        }
    }

    /// <summary>Implements <c>disconnect()</c>: stops observing every target.</summary>
    public virtual partial void Disconnect()
    {
        foreach (IntersectionObservation o in Observations)
        {
            o.Target.Ctx.Services.IntersectionObservers.Remove(this);
        }
        Observations.Clear();
    }

    /// <summary>Implements <c>takeRecords()</c>: the entries queued and not yet delivered, which are then removed from the queue.</summary>
    public virtual partial IReadOnlyList<IntersectionObserverEntry> TakeRecords()
    {
        IntersectionObserverEntry[] taken = [.. _queue];
        _queue.Clear();
        return taken;
    }
}

/// <summary>Intersection Observer §3.3 <c>IntersectionObserverEntry</c>.</summary>
public partial class IntersectionObserverEntry
{
    private double _time;
    private DOMRectReadOnly? _rootBounds;
    private DOMRectReadOnly _bounding = null!;
    private DOMRectReadOnly _intersection = null!;
    private bool _isIntersecting;
    private bool _isVisible;
    private double _ratio;
    private Element _target = null!;

    internal IntersectionObserverEntry(double time, LayoutRect? rootBounds, LayoutRect bounding, LayoutRect intersection, bool isIntersecting, double ratio, Element target)
        : this()
    {
        _time = time;
        _rootBounds = rootBounds is { } r ? new DOMRectReadOnly(r.X, r.Y, r.Width, r.Height) : null;
        _bounding = new DOMRectReadOnly(bounding.X, bounding.Y, bounding.Width, bounding.Height);
        _intersection = new DOMRectReadOnly(intersection.X, intersection.Y, intersection.Width, intersection.Height);
        _isIntersecting = isIntersecting;
        _ratio = ratio;
        _target = target;
    }

    private static DOMRectReadOnly From(DOMRectInit r) => new(r.X, r.Y, r.Width, r.Height);

    private partial void Construct(IntersectionObserverEntryInit intersectionObserverEntryInit)
    {
        ArgumentNullException.ThrowIfNull(intersectionObserverEntryInit);
        IntersectionObserverEntryInit i = intersectionObserverEntryInit;
        _time = i.Time;
        _rootBounds = i.RootBounds is { } rb ? From(rb) : null;
        _bounding = From(i.BoundingClientRect);
        _intersection = From(i.IntersectionRect);
        _isIntersecting = i.IsIntersecting;
        _isVisible = i.IsVisible;
        _ratio = i.IntersectionRatio;
        _target = i.Target;
    }

    /// <summary>Implements <c>time</c>: the monotonic time of the rendering update that computed it, in milliseconds.</summary>
    public virtual partial double Time => _time;

    /// <summary>Implements <c>rootBounds</c>: the root's rectangle with <c>rootMargin</c> applied, in viewport coordinates.</summary>
    public virtual partial DOMRectReadOnly? RootBounds => _rootBounds;

    /// <summary>Implements <c>boundingClientRect</c>: the target's rectangle in the viewport.</summary>
    public virtual partial DOMRectReadOnly BoundingClientRect => _bounding;

    /// <summary>Implements <c>intersectionRect</c>: the visible part of the target; all zero when it does not intersect.</summary>
    public virtual partial DOMRectReadOnly IntersectionRect => _intersection;

    /// <summary>Implements <c>isIntersecting</c>: true when the target and the root's rectangle overlap or touch.</summary>
    public virtual partial bool IsIntersecting => _isIntersecting;

    /// <summary>Implements <c>isVisible</c>: false, visibility is not tracked.</summary>
    public virtual partial bool IsVisible => _isVisible;

    /// <summary>Implements <c>intersectionRatio</c>: the visible area over the target's area, from 0 to 1.</summary>
    public virtual partial double IntersectionRatio => _ratio;

    /// <summary>Implements <c>target</c>.</summary>
    public virtual partial Element Target => _target;
}
