using System;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The user activation state of a window (HTML §6.4.3 "user activation"): the time of its last activation and whether it ever had one.
/// Transient activation lasts <see cref="TransientMilliseconds"/> after an activation triggering input event, as a browser's "transient activation duration".
/// </summary>
internal sealed class UserActivationState(Func<double> now)
{
    /// <summary>The transient activation duration: five seconds, the value browsers use.</summary>
    internal const double TransientMilliseconds = 5000;

    private double _last = double.NegativeInfinity;
    private bool _sticky;

    /// <summary>HTML "activation notification": an activation triggering input event happened.</summary>
    public void Activate()
    {
        _last = now();
        _sticky = true;
    }

    /// <summary>HTML "has transient activation".</summary>
    public bool HasTransient => now() - _last < TransientMilliseconds;

    /// <summary>HTML "has sticky activation".</summary>
    public bool HasSticky => _sticky;

    public double LastActivation => _last;

    /// <summary>HTML "consume user activation": true when there was a transient activation, which is then spent.</summary>
    public bool TryConsume()
    {
        if (!HasTransient)
        {
            return false;
        }

        _last = double.NegativeInfinity;
        return true;
    }
}

/// <summary>Behaviour of <c>navigator.userActivation</c> (HTML §6.4.5).</summary>
public partial class UserActivation
{
    private readonly UserActivationState? _state;

    internal UserActivation(UserActivationState state)
        : this()
    {
        _state = state;
    }

    /// <summary>Implements <c>hasBeenActive</c>: sticky activation.</summary>
    public virtual partial bool HasBeenActive => _state?.HasSticky ?? false;

    /// <summary>Implements <c>isActive</c>: transient activation.</summary>
    public virtual partial bool IsActive => _state?.HasTransient ?? false;
}
