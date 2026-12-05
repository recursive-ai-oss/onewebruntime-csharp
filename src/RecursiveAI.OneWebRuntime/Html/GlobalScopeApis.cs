using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Files;

namespace RecursiveAI.OneWebRuntime.Html;

public partial class Window
{
    /// <summary>Encodes a byte string (every code unit at most U+00FF) as base64 (HTML §8.9 <c>btoa</c>); throws InvalidCharacterError otherwise.</summary>
    public virtual partial string Btoa(string data) => Base64.Btoa(data);

    /// <summary>Decodes forgiving-base64 into a byte string (HTML §8.9 <c>atob</c>); throws InvalidCharacterError on bad input.</summary>
    public virtual partial string Atob(string data) => Base64.Atob(data);

    /// <summary>The structured clone of the value (HTML §2.7 <c>structuredClone</c>); buffers in <c>options.Transfer</c> move rather than copy.</summary>
    public virtual partial object? StructuredClone(object? value, StructuredSerializeOptions? options) =>
        Html.StructuredClone.Clone(value, options?.Transfer);
}

public partial class WorkerGlobalScope
{
    /// <summary>Encodes a byte string as base64; see <see cref="Window.Btoa"/>.</summary>
    public virtual partial string Btoa(string data) => Base64.Btoa(data);

    /// <summary>Decodes forgiving-base64; see <see cref="Window.Atob"/>.</summary>
    public virtual partial string Atob(string data) => Base64.Atob(data);

    /// <summary>The structured clone of the value; see <see cref="Window.StructuredClone(object?, StructuredSerializeOptions?)"/>.</summary>
    public virtual partial object? StructuredClone(object? value, StructuredSerializeOptions? options) =>
        Html.StructuredClone.Clone(value, options?.Transfer);
}
