using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>
/// A scriptable stand-in engine for tests of the runners. It evaluates nothing: a handler you give answers each expression,
/// and every input and capture is recorded. The real adapter for our engine implements the same two interfaces.
/// </summary>
public sealed class FakeEngineAdapter : IEngineAdapter
{
    private readonly Func<FakeEnginePage, string, JsonNode?> _evaluate;

    /// <summary>Creates a fake whose pages answer <c>EvaluateAsync</c> with <paramref name="evaluate"/> (page, expression).</summary>
    public FakeEngineAdapter(Func<FakeEnginePage, string, JsonNode?> evaluate) { _evaluate = evaluate; }

    /// <summary>Pages opened so far.</summary>
    public List<FakeEnginePage> Pages { get; } = [];

    /// <inheritdoc/>
    public string Name => "fake";

    /// <inheritdoc/>
    public Task<IEnginePage> OpenPageAsync(PageSpec spec, CancellationToken cancellationToken)
    {
        FakeEnginePage p = new(spec, _evaluate);
        Pages.Add(p);
        return Task.FromResult<IEnginePage>(p);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A page of <see cref="FakeEngineAdapter"/>.</summary>
public sealed class FakeEnginePage : IEnginePage
{
    private readonly Func<FakeEnginePage, string, JsonNode?> _evaluate;

    internal FakeEnginePage(PageSpec spec, Func<FakeEnginePage, string, JsonNode?> evaluate) { Spec = spec; _evaluate = evaluate; }

    /// <summary>What was opened.</summary>
    public PageSpec Spec { get; }
    /// <summary>Every expression evaluated, in order.</summary>
    public List<string> Expressions { get; } = [];
    /// <summary>Every input delivered, in order (<see cref="MouseInput"/>, <see cref="KeyInput"/>, <see cref="WheelInput"/>).</summary>
    public List<object> Inputs { get; } = [];
    /// <summary>The capture returned by <see cref="CaptureAsync"/>; a flat grey frame at the viewport size when null.</summary>
    public PixelBuffer? Frame { get; set; }

    /// <inheritdoc/>
    public Task<JsonNode?> EvaluateAsync(string expression, CancellationToken cancellationToken)
    {
        Expressions.Add(expression);
        try { return Task.FromResult(_evaluate(this, expression)); }
        catch (PageScriptException e) { return Task.FromException<JsonNode?>(e); }
    }

    /// <inheritdoc/>
    public Task DispatchAsync(MouseInput input, CancellationToken cancellationToken) { Inputs.Add(input); return Task.CompletedTask; }
    /// <inheritdoc/>
    public Task DispatchAsync(KeyInput input, CancellationToken cancellationToken) { Inputs.Add(input); return Task.CompletedTask; }
    /// <inheritdoc/>
    public Task DispatchAsync(WheelInput input, CancellationToken cancellationToken) { Inputs.Add(input); return Task.CompletedTask; }

    /// <inheritdoc/>
    public Task<PixelBuffer> CaptureAsync(CancellationToken cancellationToken)
    {
        if (Frame is not null) { return Task.FromResult(Frame); }
        int w = (int)(Spec.Width * Spec.DevicePixelRatio), h = (int)(Spec.Height * Spec.DevicePixelRatio);
        byte[] px = new byte[w * h * 4];
        Array.Fill(px, (byte)128);
        return Task.FromResult(new PixelBuffer(w, h, px));
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
