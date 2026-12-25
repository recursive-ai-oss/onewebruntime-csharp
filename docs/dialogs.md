# Script dialogs

`alert()`, `confirm()` and `prompt()` reach the host through `WebHost.Dialogs` (`HeadlessOptions.Dialogs` on a headless page). With no
handler they do nothing: `confirm` returns `false` and `prompt` returns `null`.

```csharp
sealed class Dialogs : IScriptDialogHandler
{
    public async ValueTask<ScriptDialogAnswer> ShowAsync(ScriptDialog dialog, CancellationToken aborted)
    {
        // dialog.Kind, dialog.Message, dialog.DefaultValue, dialog.DocumentUrl
        bool ok = await AskSomeoneAsync(dialog.Message, aborted).ConfigureAwait(false);
        return new ScriptDialogAnswer(ok, Text: null);
    }
}

var host = new WebHost { Dialogs = new Dialogs() };
```

Script is stopped in the call until the task completes, and the event-loop thread blocks with it. The task may complete on any thread. It
must not depend on work queued to the same loop, which cannot run; a host whose loop is its UI thread has to show the dialog in a nested
message loop of its own and return a completed task. Time spent in a dialog does not count against `WebHost.ScriptTimeout`. A handler that
throws dismisses the dialog and is reported to the console, not to the page.

## Closing a page that waits

`ScriptingContext.TerminateScript()` may be called from any thread. It cancels the token of a pending dialog, stops the running script and
keeps any later script of that document from running.

It also stops the layout of the document and of its frames, under way or not yet begun; queries then answer as for a document without
layout. A document that is discarded, a removed frame among them, is treated the same way.
