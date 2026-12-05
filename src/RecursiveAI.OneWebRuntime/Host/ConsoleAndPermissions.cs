using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>The console methods of the Console Standard that reach the host.</summary>
public enum ConsoleLevel
{
    /// <summary><c>console.log</c></summary>
    Log,
    /// <summary><c>console.debug</c></summary>
    Debug,
    /// <summary><c>console.info</c></summary>
    Info,
    /// <summary><c>console.warn</c></summary>
    Warn,
    /// <summary><c>console.error</c> and <c>console.assert</c> failures</summary>
    Error,
    /// <summary><c>console.dir</c> and <c>console.dirxml</c></summary>
    Dir,
    /// <summary><c>console.table</c></summary>
    Table,
    /// <summary><c>console.trace</c></summary>
    Trace,
    /// <summary><c>console.group</c> and <c>console.groupCollapsed</c>; the message is the label</summary>
    GroupStart,
    /// <summary><c>console.groupEnd</c></summary>
    GroupEnd,
    /// <summary><c>console.clear</c></summary>
    Clear,
    /// <summary><c>console.count</c>, <c>console.time</c> and their relatives; the message is the formatted line</summary>
    Timing,
}

/// <summary>One console message after the Console Standard's formatting (Printer step), ready for a sink to show.</summary>
/// <param name="Level">Which console method produced it.</param>
/// <param name="Text">The formatted text.</param>
/// <param name="Arguments">The original arguments, as engine values the sink may inspect, for tools that show structure.</param>
/// <param name="Source">The script URL, or null.</param>
/// <param name="Line">The one-based line in <paramref name="Source"/>, or 0.</param>
/// <param name="Column">The one-based column, or 0.</param>
/// <param name="Stack">A stack trace as text, one frame per line, or null.</param>
/// <param name="GroupDepth">How many <c>console.group</c>s were open when the message was written; a sink indents by it.</param>
public sealed record ConsoleMessage(
    ConsoleLevel Level,
    string Text,
    IReadOnlyList<object?> Arguments,
    string? Source = null,
    int Line = 0,
    int Column = 0,
    string? Stack = null,
    int GroupDepth = 0);

/// <summary>Receives everything a page writes to the console. The host decides whether it is shown, stored or dropped.</summary>
public interface IConsoleSink
{
    /// <summary>Called on the event-loop thread, in the order the page wrote.</summary>
    void Write(ConsoleMessage message);
}

/// <summary>A sink that drops every message.</summary>
public sealed class DiscardConsole : IConsoleSink
{
    /// <summary>The shared instance.</summary>
    public static DiscardConsole Instance { get; } = new();

    /// <inheritdoc />
    public void Write(ConsoleMessage message)
    {
    }
}

/// <summary>A sink that keeps the messages for inspection, for tests.</summary>
public sealed class RecordingConsole : IConsoleSink
{
    private readonly List<ConsoleMessage> _messages = [];

    /// <summary>The messages written so far, in order.</summary>
    public IReadOnlyList<ConsoleMessage> Messages => _messages;

    /// <inheritdoc />
    public void Write(ConsoleMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        _messages.Add(message);
    }
}

/// <summary>The state of a permission (Permissions API "permission state").</summary>
public enum PermissionState
{
    /// <summary>The user has not decided; a request would prompt.</summary>
    Prompt,
    /// <summary>Allowed.</summary>
    Granted,
    /// <summary>Refused.</summary>
    Denied,
}

/// <summary>Asks the user (or the app's policy) for a permission such as notifications, geolocation or clipboard read.</summary>
public interface IPermissionPrompt
{
    /// <summary>The current state without prompting (Permissions API <c>query()</c>).</summary>
    ValueTask<PermissionState> QueryAsync(string name, string origin, CancellationToken cancellationToken);

    /// <summary>Prompts when the state is <see cref="PermissionState.Prompt"/> and returns the outcome. Must not return <see cref="PermissionState.Prompt"/>.</summary>
    ValueTask<PermissionState> RequestAsync(string name, string origin, CancellationToken cancellationToken);
}

/// <summary>Denies every permission without asking. The default.</summary>
public sealed class DenyPermissions : IPermissionPrompt
{
    /// <summary>The shared instance.</summary>
    public static DenyPermissions Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask<PermissionState> QueryAsync(string name, string origin, CancellationToken cancellationToken) =>
        ValueTask.FromResult(PermissionState.Denied);

    /// <inheritdoc />
    public ValueTask<PermissionState> RequestAsync(string name, string origin, CancellationToken cancellationToken) =>
        ValueTask.FromResult(PermissionState.Denied);
}


/// <summary>
/// Permissions kept in memory: each name has a state a test or a host sets with <see cref="Set"/>, and a name never set has <see cref="DefaultState"/>.
/// A request never shows anything: it answers with the state, and a name in the <see cref="PermissionState.Prompt"/> state is denied.
/// </summary>
public sealed class PermissionStore : IPermissionPrompt
{
    private readonly object _gate = new();
    private readonly System.Collections.Generic.Dictionary<string, PermissionState> _states = new(StringComparer.Ordinal);

    /// <summary>The state of a name nobody set. Default <see cref="PermissionState.Denied"/>; a page that expects a user gesture to decide (the clipboard) wants <see cref="PermissionState.Prompt"/>.</summary>
    public PermissionState DefaultState { get; init; } = PermissionState.Denied;

    /// <summary>Sets the state of a permission.</summary>
    /// <param name="name">The permission's name, such as <c>clipboard-read</c>.</param>
    /// <param name="state">The state it has from now on.</param>
    public void Set(string name, PermissionState state)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_gate)
        {
            _states[name] = state;
        }
    }

    /// <inheritdoc />
    public ValueTask<PermissionState> QueryAsync(string name, string origin, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_states.TryGetValue(name, out PermissionState s) ? s : DefaultState);
        }
    }

    /// <inheritdoc />
    public async ValueTask<PermissionState> RequestAsync(string name, string origin, CancellationToken cancellationToken)
    {
        PermissionState s = await QueryAsync(name, origin, cancellationToken).ConfigureAwait(false);
        return s == PermissionState.Prompt ? PermissionState.Denied : s;
    }
}
