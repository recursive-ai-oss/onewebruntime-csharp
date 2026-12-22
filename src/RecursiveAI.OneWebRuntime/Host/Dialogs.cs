using System;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>Which dialog script asked for.</summary>
public enum ScriptDialogKind
{
    /// <summary><c>alert()</c>: there is nothing to answer.</summary>
    Alert,

    /// <summary><c>confirm()</c>: accepted or not.</summary>
    Confirm,

    /// <summary><c>prompt()</c>: a text, or dismissed.</summary>
    Prompt,

    /// <summary>A <c>beforeunload</c> listener asked to stay: accepted leaves the page, dismissed stays. There is no message.</summary>
    BeforeUnload,
}

/// <summary>A dialog a document's script is waiting on.</summary>
/// <param name="Kind">The function called.</param>
/// <param name="Message">The message, with newlines as <c>\n</c>. It is page content: show it as such.</param>
/// <param name="DefaultValue">The default of <c>prompt()</c>; empty otherwise.</param>
/// <param name="DocumentUrl">The URL of the document that asked.</param>
public sealed record ScriptDialog(ScriptDialogKind Kind, string Message, string DefaultValue, Uri DocumentUrl);

/// <summary>The answer to a <see cref="ScriptDialog"/>. The default value dismisses the dialog.</summary>
/// <param name="Accepted">True for OK.</param>
/// <param name="Text">The text of an accepted <c>prompt()</c>; null takes the dialog's default.</param>
public readonly record struct ScriptDialogAnswer(bool Accepted, string? Text = null);

/// <summary>Shows the dialogs of <c>alert</c>, <c>confirm</c> and <c>prompt</c> (<see cref="WebHost.Dialogs"/>).</summary>
public interface IScriptDialogHandler
{
    /// <summary>
    /// Called on the event-loop thread while script is stopped in the call. The loop thread blocks until the returned task completes, which
    /// may happen on any other thread; it runs no other task meanwhile, so the answer must not depend on work queued to this page's loop.
    /// No <see cref="SynchronizationContext"/> is current during the call.
    /// </summary>
    /// <param name="dialog">What to show.</param>
    /// <param name="aborted">Cancelled when the host calls <see cref="Hosting.ScriptingContext.TerminateScript"/>; the dialog is then gone and no answer is awaited.</param>
    /// <returns>The answer.</returns>
    ValueTask<ScriptDialogAnswer> ShowAsync(ScriptDialog dialog, CancellationToken aborted);
}
