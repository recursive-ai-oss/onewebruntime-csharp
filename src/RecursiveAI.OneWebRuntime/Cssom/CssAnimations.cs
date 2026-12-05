using RecursiveAI.OneWebRuntime.Animations;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary><c>CSSAnimation</c> (CSS Animations Level 2 §4.2): an animation made by an <c>animation-name</c> declaration, the same handle as every animation.</summary>
public partial class CSSAnimation
{
    internal static CSSAnimation MakeCss() => new();

    /// <summary>Implements <c>animationName</c>: the name in <c>animation-name</c>.</summary>
    public virtual partial string AnimationName => Handle?.AnimationName ?? string.Empty;
}

/// <summary><c>CSSTransition</c> (CSS Transitions Level 2 §3): an animation started by a transition.</summary>
public partial class CSSTransition
{
    internal static CSSTransition MakeCss() => new();

    /// <summary>Implements <c>transitionProperty</c>: the property that transitions, as a CSS name.</summary>
    public virtual partial string TransitionProperty => Handle?.TransitionProperty ?? string.Empty;
}
