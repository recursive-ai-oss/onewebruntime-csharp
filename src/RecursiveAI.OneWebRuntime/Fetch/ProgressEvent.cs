using System;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>Behaviour of <c>ProgressEvent</c> (Progress Events §2): how much of a transfer is done, and whether the total is known.</summary>
public partial class ProgressEvent
{
    private bool _lengthComputable;
    private double _loaded;
    private double _total;

    private partial void Construct(string type, ProgressEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _lengthComputable = eventInitDict?.LengthComputable ?? false;
        _loaded = eventInitDict?.Loaded ?? 0;
        _total = eventInitDict?.Total ?? 0;
    }

    /// <summary>True when the total is known (<c>lengthComputable</c>).</summary>
    public virtual partial bool LengthComputable => _lengthComputable;

    /// <summary>The amount transferred so far, in bytes (<c>loaded</c>).</summary>
    public virtual partial double Loaded => _loaded;

    /// <summary>The total amount, in bytes, or 0 when unknown (<c>total</c>).</summary>
    public virtual partial double Total => _total;
}
