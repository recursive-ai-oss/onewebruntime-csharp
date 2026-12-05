using System;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Headless;

/// <summary>The loading state of a <see cref="FontFaceSet"/> (CSS Font Loading §4.2).</summary>
public enum FontFaceSetStatus
{
    /// <summary>A face is loading.</summary>
    Loading,
    /// <summary>No face is loading.</summary>
    Loaded,
}

/// <summary>
/// The page's font set as <c>document.fonts</c> reports it, minimal: <see cref="Ready"/>, <see cref="Status"/> and <see cref="Check"/>.
/// </summary>
/// <remarks>
/// <para>CSS Font Loading §4.2 resolves <c>ready</c> once the document has no face loading and layout has finished. The renderer does not
/// report per-face loading state yet, so the set resolves <see cref="Ready"/> after the first rendering update that follows the load
/// event and reports <see cref="FontFaceSetStatus.Loaded"/> from then on. Faces the page declares load while that update lays out.</para>
/// <para>Event-loop thread only.</para>
/// </remarks>
public sealed class FontFaceSet
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal FontFaceSet()
    {
    }

    /// <summary>Completes after the rendering update in which no face is loading; see the remarks for what that means today.</summary>
    public Task Ready => _ready.Task;

    /// <summary><see cref="FontFaceSetStatus.Loading"/> until <see cref="Ready"/> completes.</summary>
    public FontFaceSetStatus Status => _ready.Task.IsCompleted ? FontFaceSetStatus.Loaded : FontFaceSetStatus.Loading;

    /// <summary>
    /// <c>check()</c>: true when every face the font shorthand needs is loaded. With no per-face state, true once <see cref="Ready"/> has
    /// completed and false before.
    /// </summary>
    /// <param name="font">A CSS font shorthand, such as <c>12px serif</c>.</param>
    /// <param name="text">The text to check; empty by default.</param>
    /// <exception cref="ArgumentException"><paramref name="font"/> is empty.</exception>
    public bool Check(string font, string text = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(font);
        ArgumentNullException.ThrowIfNull(text);
        return Status == FontFaceSetStatus.Loaded;
    }

    internal void MarkLoaded() => _ready.TrySetResult();
}
