using System;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Csp;

public partial class SecurityPolicyViolationEvent
{
    private SecurityPolicyViolationEventInit _init = new();

    private partial void Construct(string type, SecurityPolicyViolationEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _init = eventInitDict ?? _init;
    }

    /// <summary><c>documentURI</c>.</summary>
    public virtual partial string DocumentURI => _init.DocumentURI;

    /// <summary><c>referrer</c>.</summary>
    public virtual partial string Referrer => _init.Referrer;

    /// <summary><c>blockedURI</c>.</summary>
    public virtual partial string BlockedURI => _init.BlockedURI;

    /// <summary><c>effectiveDirective</c>.</summary>
    public virtual partial string EffectiveDirective => _init.EffectiveDirective;

    /// <summary><c>violatedDirective</c>.</summary>
    public virtual partial string ViolatedDirective => _init.ViolatedDirective;

    /// <summary><c>originalPolicy</c>.</summary>
    public virtual partial string OriginalPolicy => _init.OriginalPolicy;

    /// <summary><c>sourceFile</c>.</summary>
    public virtual partial string SourceFile => _init.SourceFile;

    /// <summary><c>sample</c>.</summary>
    public virtual partial string Sample => _init.Sample;

    /// <summary><c>disposition</c>.</summary>
    public virtual partial SecurityPolicyViolationEventDisposition Disposition => _init.Disposition;

    /// <summary><c>statusCode</c>.</summary>
    public virtual partial ushort StatusCode => _init.StatusCode;

    /// <summary><c>lineNumber</c>.</summary>
    public virtual partial uint LineNumber => _init.LineNumber;

    /// <summary><c>columnNumber</c>.</summary>
    public virtual partial uint ColumnNumber => _init.ColumnNumber;
}
