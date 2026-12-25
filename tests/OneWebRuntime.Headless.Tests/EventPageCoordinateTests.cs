using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// The page coordinates of mouse and touch events, as Chrome 156 gives them.
public sealed class EventPageCoordinateTests
{
    private static string Log(HeadlessPage page) => string.Join(" | ", page.Console.Select(m => m.Text));

    private const string Page = "<!doctype html><body style=margin:0><div id=t style='height:50px'>t</div><div id=tall style='height:3000px'></div><script>"
        + "const v = e => e.clientY + ',' + e.pageY;</script>";

    [Fact]
    public void Page_coordinates_are_those_of_when_the_event_was_made()
    {
        using HeadlessPage page = Pages.Open(Page + "<script>"
            + "scrollTo(0, 100); const none = new MouseEvent('click', { clientY: 60 }), own = new MouseEvent('click', { view: window, clientY: 60 });"
            + "console.log(v(none)); console.log(v(own)); scrollTo(0, 250); console.log(v(own));"
            + "t.addEventListener('click', e => { console.log(v(e)); scrollTo(0, 300); console.log(v(e)) }, { once: true }); t.dispatchEvent(own);"
            + "own.initMouseEvent('click', true, true, window, 0, 0, 0, 0, 6); console.log(v(own));"
            + "own.initMouseEvent('click', true, true, null, 0, 0, 0, 0, 6); console.log(v(own));"
            + "t.addEventListener('click', e => { window.kept = e }, { once: true }); t.click(); scrollTo(0, 40); console.log(v(kept));</script>");
        page.RunUntilIdle();
        Assert.Equal("60,60 | 60,160 | 60,160 | 60,160 | 60,160 | 6,306 | 6,6 | 0,300", Log(page));
    }

    [Fact]
    public void Reading_them_after_a_removal_lays_nothing_out()
    {
        using HeadlessPage page = Pages.Open(Page + "<script>scrollTo(0, 1000); t.addEventListener('click', e => console.log(v(e)), { once: true });</script>");
        page.RunUntilIdle();
        bool pending = false;
        page.RunOnLoop(() =>
        {
            page.DomDocument.GetElementById("tall")!.Remove();
            ((Html.HTMLElement)page.DomDocument.GetElementById("t")!).Click();
            pending = page.View.HasPendingChanges;
        });
        Assert.Equal("0,1000", Log(page));
        Assert.True(pending, "the page was laid out");
    }

    [Fact]
    public void An_event_from_input_has_the_scroll_offset_of_its_dispatch()
    {
        using HeadlessPage page = Pages.Open(Page + "<script>scrollTo(0, 20);"
            + "addEventListener('pointerdown', e => { console.log(v(e)); scrollTo(0, 200); console.log(v(e)) }); document.addEventListener('click', e => console.log(v(e)));</script>");
        page.RunUntilIdle();
        page.Interact(i => i.ClickAt(5, 5));
        // The click is made after the listener scrolled.
        Assert.Equal("5,25 | 5,25 | 5,205", Log(page));
    }

    [Fact]
    public void Coalesced_events_have_the_page_coordinates_of_their_event()
    {
        using HeadlessPage page = Pages.Open(Page + "<script>scrollTo(0, 100);"
            + "addEventListener('pointermove', e => console.log([v(e), ...e.getCoalescedEvents().map(v)].join(' ')))</script>");
        page.RunUntilIdle();
        page.Interact(i => i.MoveTo(5, 5));
        Assert.Equal("5,105 5,105", Log(page));
    }
}
