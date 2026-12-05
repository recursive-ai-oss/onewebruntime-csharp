using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Animations;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Dom;

// Web Animations 1 §6.7 (Animatable) and §6.8 (DocumentOrShadowRoot): animate() and getAnimations().
public partial class Element
{
    /// <summary>
    /// Implements <c>animate()</c>: makes an animation of this element from <paramref name="keyframes"/> and plays it. The keyframes are an
    /// array or iterable of keyframe objects, or one object whose properties are lists of values (from C#: a sequence of dictionaries,
    /// a dictionary of lists, or <see cref="KeyframeData"/> values). <paramref name="options"/> is the duration in milliseconds or a
    /// <see cref="KeyframeAnimationOptions"/>.
    /// </summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c>: invalid keyframes or timing.</exception>
    /// <exception cref="DomException"><c>NotSupportedError</c> when the host does not lay the document out (there is no animation model), or for a pseudo-element other than <c>::before</c> and <c>::after</c>.</exception>
    public virtual partial Animation Animate(object? keyframes, Union<double, KeyframeAnimationOptions>? options)
    {
        AnimationHost host = Ctx.Animations;
        if (host.Layout is not { } layout)
        {
            throw new DomException("animate() needs a document the host lays out.", "NotSupportedError");
        }
        KeyframeAnimationOptions? o = options is { } u && u.Is2 ? u.As2() : null;
        string? pseudo = KeyframeEffect.NormalizePseudoElement(o?.PseudoElement);
        List<KeyframeData> list = Keyframes.Process(keyframes);
        TimingData timing = TimingConvert.From(options);
        double origin = (o?.Timeline as DocumentTimeline)?.OriginTime ?? 0;
        AnimationHandle handle = layout.Animate(MNode, pseudo, list, timing, o?.Composite ?? CompositeOperation.Replace, origin, play: true);
        if (o is { Id.Length: > 0 })
        {
            handle.Id = o.Id;
        }
        host.Changed();
        return host.Wrap(handle);
    }

    /// <summary>Implements <c>getAnimations()</c>: the animations whose effect targets this element (and with <c>subtree</c> its descendants), in composite order; empty without an animation model.</summary>
    public virtual partial IReadOnlyList<Animation> GetAnimations(GetAnimationsOptions? options)
    {
        AnimationHost host = Ctx.Animations;
        if (host.Layout is not { } layout)
        {
            return [];
        }
        string? pseudo = KeyframeEffect.NormalizePseudoElement(options?.PseudoElement);
        var result = new List<Animation>();
        foreach (AnimationHandle h in pseudo is null ? layout.GetAnimations(MNode, options?.Subtree ?? false) : layout.GetPseudoElementAnimations(MNode, pseudo))
        {
            result.Add(host.Wrap(h));
        }
        return result;
    }
}

public partial class Document
{
    /// <summary>Implements <c>timeline</c>: the document's default timeline. Its <c>currentTime</c> is null when the host does not lay the document out.</summary>
    public virtual partial DocumentTimeline Timeline => Ctx.Animations.Timeline;

    /// <summary>Implements <c>getAnimations()</c>: every relevant animation of the document, in composite order; empty without an animation model.</summary>
    public virtual partial IReadOnlyList<Animation> GetAnimations()
    {
        AnimationHost host = Ctx.Animations;
        var result = new List<Animation>();
        if (host.Layout is { } layout)
        {
            foreach (AnimationHandle h in layout.GetAnimations(null, false))
            {
                result.Add(host.Wrap(h));
            }
        }
        return result;
    }
}

public partial class ShadowRoot
{
    /// <summary>Implements <c>getAnimations()</c>: the document's relevant animations whose target is in this shadow tree.</summary>
    public virtual partial IReadOnlyList<Animation> GetAnimations()
    {
        AnimationHost host = Ctx.Animations;
        var result = new List<Animation>();
        if (host.Layout is { } layout)
        {
            foreach (AnimationHandle h in layout.GetAnimations(null, false))
            {
                if (h.Target is { IsNull: false } t && Ctx.Wrap(t) is { } n && ReferenceEquals(n.GetRootNode(), this))
                {
                    result.Add(host.Wrap(h));
                }
            }
        }
        return result;
    }
}

public partial class Document
{
    /// <summary>Implements <c>fonts</c> (CSS Font Loading 3 §4): the document's font set.</summary>
    public virtual partial RecursiveAI.OneWebRuntime.Fonts.FontFaceSet Fonts => Ctx.Fonts.Set;
}
