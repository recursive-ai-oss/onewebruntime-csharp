using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// Script of a document that was left while it was still on the stack (its host pumped tasks under a dialog) cannot act on the tab.
public sealed class LeftBehindTests(ITestOutputHelper output)
{
    private sealed class Leaves(Action leave) : IScriptDialogHandler
    {
        public ValueTask<ScriptDialogAnswer> ShowAsync(ScriptDialog dialog, CancellationToken aborted)
        {
            leave();
            return new(new ScriptDialogAnswer(true));
        }
    }

    private (string Log, string Url, int Length, string State) Run(string afterTheLeave, string next)
    {
        var sync = new ManualSynchronizationContext();
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var resolver = new TestResolver();
        var console = new RecordingConsole();
        Navigable navigable = null!;
        void Pump()
        {
            for (int i = 0; i < 100; i++)
            {
                sync.RunUntilEmpty();
                Thread.Sleep(2);
            }
        }

        var dialogs = new Leaves(() =>
        {
            _ = navigable.NavigateAsync(new Uri(next));
            Pump();
        });
        resolver.Add("https://app.test/a", "<script>setTimeout(() => { alert('x'); " + afterTheLeave + " }, 0)</script>", "text/html", 200);
        resolver.Add(next, "<p>b</p>", "text/html", 200);
        resolver.Add("https://app.test/c", "<p>c</p>", "text/html", 200);
        navigable = Navigable.Create(new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = sync, Resolver = resolver, Console = console, Dialogs = dialogs });
        _ = navigable.NavigateAsync(new Uri("https://app.test/a"));
        Pump();
        clock.Advance(TimeSpan.FromMilliseconds(10));
        Pump();
        string log = string.Join(" / ", console.Messages.Select(m => m.Text));
        string url = navigable.ActiveContext.DocumentUrl.AbsoluteUri;
        string state = navigable.ActiveContext.Engine.ToDisplayString(navigable.ActiveContext.Engine.Evaluate("location.href + ' length=' + history.length + ' state=' + history.state"));
        output.WriteLine($"log: {log} | document: {url} | {state}");
        return (log, url, 0, state);
    }

    [Fact]
    public void It_cannot_navigate_the_tab_by_form()
    {
        var result = Run("document.body.innerHTML = '<form action=/c target=_top></form>'; document.querySelector('form').submit()", "https://app.test/b");
        Assert.Equal("https://app.test/b length=2 state=null", result.State);
    }

    [Fact]
    public void It_cannot_navigate_the_tab_by_link()
    {
        var result = Run("document.body.innerHTML = '<a href=/c target=_top>x</a>'; document.querySelector('a').click()", "https://app.test/b");
        Assert.Equal("https://app.test/b length=2 state=null", result.State);
    }

    [Fact]
    public void It_cannot_navigate_the_tab_by_location()
    {
        var result = Run("window.close(); window.stop(); location.href = '/c'; location.reload()", "https://app.test/b");
        Assert.Equal("https://app.test/b length=2 state=null", result.State);
    }

    [Fact]
    public void It_cannot_navigate_the_tab_by_job()
    {
        var result = Run("Promise.resolve().then(() => { console.log('job ran'); window.open('/c', '_top'); try { history.replaceState(1, '') } catch {} location.replace('/c'); navigation.navigate('/c').committed.catch(() => {}) })", "https://app.test/b");
        Assert.Equal("https://app.test/b length=2 state=null", result.State);
    }

    [Fact]
    public void It_cannot_add_to_the_history_of_the_page_now_shown()
    {
        var result = Run("try { history.pushState('old', '') } catch (e) { console.log(e.name) }", "https://app.test/b");
        Assert.Equal("https://app.test/b length=2 state=null", result.State);
        Assert.Equal("SecurityError", result.Log);
    }

    [Fact]
    public void It_cannot_learn_the_address_of_another_origins_page_from_history()
    {
        var result = Run("try { history.pushState(1, '', 'https://elsewhere.test/') } catch (e) { console.log(e.message) }", "https://other.test/b?secret=1");
        Assert.DoesNotContain("secret", result.Log, StringComparison.Ordinal);
    }

    [Fact]
    public void It_cannot_navigate_the_tab_by_open_from_a_job()
    {
        var result = Run("Promise.resolve().then(() => { console.log('job ran'); window.open('/c', '_self') })", "https://app.test/b");
        Assert.Equal("https://app.test/b", result.Url);
    }
}
