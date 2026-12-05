using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;

namespace RecursiveAI.OneWebRuntime.Observers;

/// <summary>One observed element of a <see cref="ResizeObserver"/> (Resize Observer §3.1 "ResizeObservation").</summary>
internal sealed class ResizeObservation(Element target, ResizeObserverBoxOptions box, LayoutServices services)
{
    public Element Target { get; } = target;

    public ResizeObserverBoxOptions Box { get; } = box;

    public LayoutServices Services { get; } = services;

    /// <summary>The size last reported for <see cref="Box"/>: inline then block, zero until the first report.</summary>
    public double LastWidth { get; set; }

    public double LastHeight { get; set; }
}

/// <summary>
/// Resize Observer §3.2: reports changes of an element's content box, border box or device-pixel content box. Observations run in the
/// rendering update after style and layout (HTML §8.1.7.3), through the document's layout provider; a document without one reports nothing.
/// </summary>
public partial class ResizeObserver
{
    private ResizeObserverCallback _callback = null!;

    internal List<ResizeObservation> Observations { get; } = [];

    internal List<ResizeObservation> ActiveTargets { get; } = [];

    internal List<ResizeObservation> SkippedTargets { get; } = [];

    internal ResizeObserverCallback Callback => _callback;

    private partial void Construct(ResizeObserverCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _callback = callback;
    }

    /// <summary>
    /// Implements <c>observe(target, options)</c> (Resize Observer §3.2.2). Observing an element that is already observed starts a new
    /// observation, so the next update reports its size again.
    /// </summary>
    public virtual partial void Observe(Element target, ResizeObserverOptions? options)
    {
        ArgumentNullException.ThrowIfNull(target);
        Unobserve(target);
        LayoutServices services = target.Ctx.Services;
        Observations.Add(new ResizeObservation(target, options?.Box ?? ResizeObserverBoxOptions.ContentBox, services));
        if (!services.ResizeObservers.Contains(this))
        {
            services.ResizeObservers.Add(this);
        }
        services.EnsureSteps();
        services.RequestFrame();
    }

    /// <summary>Implements <c>unobserve(target)</c>: stops observing the element; nothing happens when it was not observed.</summary>
    public virtual partial void Unobserve(Element target)
    {
        ArgumentNullException.ThrowIfNull(target);
        LayoutServices? services = null;
        for (int i = Observations.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(Observations[i].Target, target))
            {
                services = Observations[i].Services;
                ActiveTargets.Remove(Observations[i]);
                SkippedTargets.Remove(Observations[i]);
                Observations.RemoveAt(i);
            }
        }
        if (services is not null)
        {
            Release(services);
        }
    }

    /// <summary>Implements <c>disconnect()</c>: stops observing every element and drops what was gathered but not delivered.</summary>
    public virtual partial void Disconnect()
    {
        var services = new List<LayoutServices>();
        foreach (ResizeObservation o in Observations)
        {
            if (!services.Contains(o.Services))
            {
                services.Add(o.Services);
            }
        }
        Observations.Clear();
        ActiveTargets.Clear();
        SkippedTargets.Clear();
        foreach (LayoutServices s in services)
        {
            s.ResizeObservers.Remove(this);
        }
    }

    private void Release(LayoutServices services)
    {
        foreach (ResizeObservation o in Observations)
        {
            if (ReferenceEquals(o.Services, services))
            {
                return;
            }
        }
        services.ResizeObservers.Remove(this);
    }
}

/// <summary>Resize Observer §3.3 <c>ResizeObserverSize</c>: one size in the element's writing mode (always horizontal here, so inline is the width).</summary>
public partial class ResizeObserverSize
{
    private readonly double _inline;
    private readonly double _block;

    internal ResizeObserverSize(double inlineSize, double blockSize)
        : this()
    {
        _inline = inlineSize;
        _block = blockSize;
    }

    /// <summary>Implements <c>inlineSize</c>.</summary>
    public virtual partial double InlineSize => _inline;

    /// <summary>Implements <c>blockSize</c>.</summary>
    public virtual partial double BlockSize => _block;
}

/// <summary>Resize Observer §3.4 <c>ResizeObserverEntry</c>: the sizes of an element when the observer was notified.</summary>
public partial class ResizeObserverEntry
{
    private readonly Element _target = null!;
    private readonly DOMRectReadOnly _contentRect = null!;
    private readonly ResizeObserverSize[] _border = [];
    private readonly ResizeObserverSize[] _content = [];
    private readonly ResizeObserverSize[] _device = [];

    internal ResizeObserverEntry(Element target, DOMRectReadOnly contentRect, ResizeObserverSize border, ResizeObserverSize content, ResizeObserverSize device)
        : this()
    {
        _target = target;
        _contentRect = contentRect;
        _border = [border];
        _content = [content];
        _device = [device];
    }

    /// <summary>Implements <c>target</c>.</summary>
    public virtual partial Element Target => _target;

    /// <summary>Implements <c>contentRect</c>: the content box with its origin at the padding edge (x = left padding, y = top padding).</summary>
    public virtual partial DOMRectReadOnly ContentRect => _contentRect;

    /// <summary>Implements <c>borderBoxSize</c>: one size.</summary>
    public virtual partial IReadOnlyList<ResizeObserverSize> BorderBoxSize => _border;

    /// <summary>Implements <c>contentBoxSize</c>: one size.</summary>
    public virtual partial IReadOnlyList<ResizeObserverSize> ContentBoxSize => _content;

    /// <summary>Implements <c>devicePixelContentBoxSize</c>: the content box in device pixels, rounded; one size.</summary>
    public virtual partial IReadOnlyList<ResizeObserverSize> DevicePixelContentBoxSize => _device;
}
