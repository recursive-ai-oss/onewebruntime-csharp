using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class DialogTests
{
    private sealed class Dialogs(Func<ScriptDialog, CancellationToken, ValueTask<ScriptDialogAnswer>> answer) : IScriptDialogHandler
    {
        public List<ScriptDialog> Shown { get; } = [];

        public ValueTask<ScriptDialogAnswer> ShowAsync(ScriptDialog dialog, CancellationToken aborted)
        {
            Shown.Add(dialog);
            return answer(dialog, aborted);
        }
    }

    private static string Log(HeadlessPage page) => string.Join("|", page.Console.Select(m => m.Text));

    private static HeadlessPage Load(string html, IScriptDialogHandler? dialogs, TimeSpan? timeout = null) =>
        HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions
        {
            Resolver = new MapResolver().Add("/index.html", html),
            Dialogs = dialogs,
            ScriptTimeout = timeout ?? TimeSpan.FromSeconds(15),
        });

    private const string Ask = "<script>console.log(String(alert('a\\r\\nb')), confirm('sure?'), String(prompt('name', 'x')), String(prompt('again', 'y')), String(prompt('no')))</script>";

    [Fact]
    public void Without_a_handler_dialogs_are_dismissed()
    {
        using HeadlessPage page = Load(Ask, null);
        Assert.Equal("undefined false null null null", Log(page));
    }

    [Fact]
    public void The_handler_receives_the_dialog_and_answers_from_another_thread()
    {
        var dialogs = new Dialogs((dialog, _) => new ValueTask<ScriptDialogAnswer>(Task.Run(async () =>
        {
            await Task.Delay(20);
            return dialog.Message switch
            {
                "sure?" => new ScriptDialogAnswer(true),
                "name" => new ScriptDialogAnswer(true, "Ada"),
                "again" => new ScriptDialogAnswer(true),
                _ => default,
            };
        })));
        // The wait is longer than the script's time budget in total and does not count against it.
        using HeadlessPage page = Load(Ask, dialogs, TimeSpan.FromMilliseconds(500));
        Assert.Equal("undefined true Ada y null", Log(page));
        Assert.Equal([ScriptDialogKind.Alert, ScriptDialogKind.Confirm, ScriptDialogKind.Prompt, ScriptDialogKind.Prompt, ScriptDialogKind.Prompt], dialogs.Shown.Select(d => d.Kind));
        Assert.Equal("a\nb", dialogs.Shown[0].Message);
        Assert.Equal("x", dialogs.Shown[2].DefaultValue);
        Assert.Equal(new Uri(Pages.Root, "index.html"), dialogs.Shown[0].DocumentUrl);
    }

    [Fact]
    public void A_host_can_close_the_page_while_a_dialog_waits()
    {
        HeadlessPage? page = null;
        var cancelled = new ManualResetEventSlim();
        var dialogs = new Dialogs((_, aborted) =>
        {
            aborted.Register(cancelled.Set);
            Task.Run(async () =>
            {
                await Task.Delay(20);
                page!.Script.TerminateScript();
            }, CancellationToken.None);
            return new ValueTask<ScriptDialogAnswer>(new TaskCompletionSource<ScriptDialogAnswer>().Task);
        });
        using (page = Load("<script>function go() { confirm('stay?'); for (;;) { alert('again'); } }</script>", dialogs))
        {
            page.RunOnLoop(() => page.Script.RunClassicScript("go()", "go.js"));
            Assert.True(cancelled.Wait(TimeSpan.FromSeconds(10)));
            Assert.Single(dialogs.Shown);
        }
    }

    [Fact]
    public void A_failing_handler_dismisses_the_dialog()
    {
        using HeadlessPage page = Load("<script>onerror = () => console.log('page saw it'); console.log(confirm('?'))</script>", new Dialogs((_, _) => throw new InvalidOperationException("broken")));
        Assert.Equal("The dialog handler failed: broken|false", Log(page));
    }
}
