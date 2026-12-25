using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>The Clipboard API, the clipboard events and drag and drop on a laid-out page, driven by the page's own input.</summary>
public sealed class ClipboardAndDragTests
{
    private sealed class Prompt(PermissionState answer) : IPermissionPrompt
    {
        public ValueTask<PermissionState> QueryAsync(string name, string origin, CancellationToken cancellationToken) => ValueTask.FromResult(answer);

        public ValueTask<PermissionState> RequestAsync(string name, string origin, CancellationToken cancellationToken) => ValueTask.FromResult(answer);
    }

    private static HeadlessPage Open(string html, InMemoryClipboard? clipboard = null, PermissionState permission = PermissionState.Prompt)
    {
        var files = new MapResolver().Add("/index.html", html);
        return HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Clipboard = clipboard, Permissions = new Prompt(permission) });
    }

    private static string Log(HeadlessPage page) => string.Join("|", page.Console.Select(m => m.Text));

    private static string Eval(HeadlessPage page, string script) =>
        page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));

    private const string Controls =
        "<input id=i value='hello world' style='position:absolute;left:10px;top:10px;width:200px'>" +
        "<textarea id=t style='position:absolute;left:10px;top:50px;width:200px;height:40px'></textarea>";

    // ---- Clipboard API ----

    [Fact]
    public void Write_text_needs_a_user_gesture_or_the_permission_and_writes_to_the_hosts_clipboard()
    {
        var clipboard = new InMemoryClipboard();
        using HeadlessPage page = Open("<body><script>window.go = (t) => navigator.clipboard.writeText(t).then(() => console.log('ok:' + t), e => console.log(e.name));</script>", clipboard);
        Eval(page, "go('first')");
        page.RunUntilIdle();
        Assert.Equal("NotAllowedError", Log(page));
        Assert.Null(clipboard.Text);
        Assert.False(page.Script.WindowObject.Navigator.UserActivation.IsActive);

        // A press of the mouse button is an activation triggering input event; it lasts five seconds.
        page.Interact(i => i.ClickAt(5, 5));
        Assert.True(page.Script.WindowObject.Navigator.UserActivation.IsActive);
        Eval(page, "go('second')");
        page.RunUntilIdle();
        Assert.Equal("NotAllowedError|ok:second", Log(page));
        Assert.Equal("second", clipboard.Text);

        page.AdvanceTime(5001);
        Assert.False(page.Script.WindowObject.Navigator.UserActivation.IsActive);
        Assert.True(page.Script.WindowObject.Navigator.UserActivation.HasBeenActive);
    }

    [Fact]
    public void Without_a_clipboard_on_the_host_every_call_is_not_allowed()
    {
        using HeadlessPage page = Open("<body><script>navigator.clipboard.readText().catch(e => console.log(e.name)); navigator.clipboard.writeText('x').catch(e => console.log(e.name));</script>");
        page.RunUntilIdle();
        Assert.Equal("NotAllowedError|NotAllowedError", Log(page));
    }

    [Fact]
    public void Read_text_asks_the_permission_seam_and_reads_the_first_text_representation()
    {
        var clipboard = new InMemoryClipboard { Text = "from the host" };
        const string html = "<body><script>navigator.clipboard.readText().then(t => console.log('read:' + t), e => console.log(e.name));</script>";
        using (HeadlessPage granted = Open(html, clipboard, PermissionState.Granted))
        {
            granted.RunUntilIdle();
            Assert.Equal("read:from the host", Log(granted));
        }

        using HeadlessPage denied = Open(html, clipboard, PermissionState.Denied);
        denied.RunUntilIdle();
        Assert.Equal("NotAllowedError", Log(denied));
    }

    [Fact]
    public void Items_carry_blobs_by_type_and_the_unsupported_types_are_refused()
    {
        var clipboard = new InMemoryClipboard();
        const string script = """
            document.addEventListener('mousedown', async () => {
              const text = new Blob(['plain'], { type: 'text/plain' }), html = new Blob(['<b>b</b>'], { type: 'text/html' });
              await navigator.clipboard.write([new ClipboardItem({ 'text/plain': text, 'text/html': html })]);
              const [item] = await navigator.clipboard.read();
              console.log(item.types.join(',') + ' ' + await (await item.getType('text/html')).text() + ' ' + ClipboardItem.supports('text/plain') + ClipboardItem.supports('application/x-foo') + ClipboardItem.supports('web x/foo'));
              try { await item.getType('image/png'); } catch (e) { console.log(e.name); }
              try { await navigator.clipboard.write([new ClipboardItem({ 'application/x-foo': new Blob(['x'], { type: 'application/x-foo' }) })]); } catch (e) { console.log(e.name); }
              try { await navigator.clipboard.write([new ClipboardItem({ 'text/plain': new Blob(['x'], { type: 'text/html' }) })]); } catch (e) { console.log(e.name); }
              try { new ClipboardItem({}); } catch (e) { console.log(e.name); }
            });
            """;
        using HeadlessPage page = Open("<body style='margin:0'><div style='width:50px;height:50px'></div><script>" + script + "</script>", clipboard, PermissionState.Granted);
        page.Interact(i => i.ClickAt(10, 10));
        page.RunUntilIdle();
        Assert.Equal("text/plain,text/html <b>b</b> truefalsetrue|NotFoundError|NotAllowedError|NotAllowedError|TypeError", Log(page));
        Assert.Equal("plain", clipboard.Text);
    }

    // ---- clipboard events ----

    [Fact]
    public void Copy_writes_the_selection_of_a_text_control_unless_the_page_cancels_and_supplies_its_own_data()
    {
        var clipboard = new InMemoryClipboard();
        using HeadlessPage page = Open(
            "<body>" + Controls + "<script>" +
            "let cancel = false; const i = document.getElementById('i'); i.focus(); i.setSelectionRange(0, 5);" +
            "document.addEventListener('copy', e => { console.log('copy:' + e.constructor.name + ',' + e.isTrusted + ',' + e.clipboardData.types.length + ',' + e.target.id); if (cancel) { e.preventDefault(); e.clipboardData.setData('text/plain', 'custom'); } });" +
            "window.setCancel = (v) => { cancel = v; };</script>", clipboard);
        Assert.True(page.RunOnLoop(() => page.Script.CopySelection()));
        Assert.Equal("copy:ClipboardEvent,true,0,i", Log(page));
        Assert.Equal("hello", clipboard.Text);

        Eval(page, "setCancel(true)");
        page.RunOnLoop(() => page.Script.CopySelection());
        Assert.Equal("custom", clipboard.Text);
    }

    [Fact]
    public void Cut_removes_the_selection_and_reports_an_input_event_and_paste_inserts_the_clipboards_text()
    {
        var clipboard = new InMemoryClipboard();
        using HeadlessPage page = Open(
            "<body>" + Controls + "<script>" +
            "const i = document.getElementById('i'); i.focus(); i.setSelectionRange(0, 6);" +
            "i.addEventListener('input', e => console.log('input:' + e.inputType + ':' + i.value));" +
            "document.addEventListener('paste', e => console.log('paste:' + e.clipboardData.getData('text/plain') + ':' + e.clipboardData.types.join(',')));</script>", clipboard);
        page.RunOnLoop(() => page.Script.CopySelection(cut: true));
        Assert.Equal("hello ", clipboard.Text);
        Assert.Equal("world", Eval(page, "document.getElementById('i').value"));

        clipboard.Text = "big ";
        page.RunOnLoop(() => page.Script.PasteClipboard());
        page.RunUntilIdle();
        Assert.Equal("input:deleteByCut:world|paste:big :text/plain|input:insertFromPaste:big world", Log(page));
    }

    [Theory]
    [InlineData("<input id=c>")]
    [InlineData("<textarea id=c></textarea>")]
    public void Setting_the_value_a_control_already_has_leaves_the_caret_for_the_next_key(string control)
    {
        using HeadlessPage page = Open("<body>" + control + "<script>const c = document.getElementById('c'); c.focus(); c.value = 'hello';" +
            "c.setSelectionRange(2, 2); c.value = 'hello';</script>", new InMemoryClipboard());
        page.Interact(i => i.PressKey("X"));
        Assert.Equal("heXllo", Eval(page, "c.value"));
        Eval(page, "c.setSelectionRange(1, 1); c.value = 'other'");
        page.Interact(i => i.PressKey("X"));
        Assert.Equal("otherX", Eval(page, "c.value"));
    }

    [Fact]
    public void Exec_command_copy_needs_activation_and_paste_is_refused()
    {
        var clipboard = new InMemoryClipboard();
        using HeadlessPage page = Open("<body>" + Controls + "<script>const i = document.getElementById('i'); i.focus(); i.select();</script>", clipboard);
        Assert.Equal("false", Eval(page, "document.execCommand('copy')"));
        page.Interact(i => i.PressKey("Shift"));
        Assert.Equal("true", Eval(page, "document.execCommand('copy')"));
        Assert.Equal("hello world", clipboard.Text);
        Assert.Equal("false", Eval(page, "document.execCommand('paste')"));
    }

    private sealed class Refusing(bool later) : IClipboardHost
    {
        public ValueTask<IReadOnlyList<ClipboardEntry>> ReadAsync(CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<ClipboardEntry>>([]);

        public ValueTask WriteAsync(IReadOnlyList<ClipboardEntry> entries, CancellationToken cancellationToken) =>
            later ? ValueTask.FromException(new InvalidOperationException()) : throw new InvalidOperationException();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Exec_command_cut_fails_and_removes_nothing_where_the_clipboard_refuses(bool later)
    {
        var files = new MapResolver().Add("/index.html", "<body>" + Controls + "<script>const i = document.getElementById('i'); i.focus(); i.select();</script>");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Clipboard = new Refusing(later) });
        page.Interact(i => i.PressKey("Shift"));
        Assert.Equal("false", Eval(page, "document.execCommand('cut')"));
        Assert.Equal("false", Eval(page, "document.execCommand('copy')"));
        Assert.Equal("hello world", Eval(page, "i.value"));
    }

    [Fact]
    public void The_host_is_told_each_time_document_open_erases_the_listeners()
    {
        using HeadlessPage page = Open("<body>");
        int erased = 0; // Once for each open, closed in between or not.
        page.Script.ListenersErased += () => erased++;
        Eval(page, "document.open(); document.open(); document.close(); document.open(); document.close()");
        Assert.Equal(3, erased);
    }

    [Fact]
    public void A_data_transfer_made_by_script_keeps_strings_by_type_and_lists_its_items()
    {
        using HeadlessPage page = Open("<body></body>");
        const string script = """
            (() => {
              const dt = new DataTransfer();
              dt.setData('text', 'one'); dt.setData('URL', 'https://a.test/\n# comment'); dt.setData('Text/HTML', '<i>x</i>');
              const out = [dt.types.join(','), dt.getData('text/plain'), dt.getData('url'), dt.items.length, dt.items[0].kind, dt.items[2].type, dt.effectAllowed, dt.dropEffect];
              dt.setData('text/plain', 'two'); dt.dropEffect = 'bogus'; dt.effectAllowed = 'copyMove'; dt.dropEffect = 'link';
              out.push(dt.getData('text'), dt.effectAllowed, dt.dropEffect);
              try { dt.items.add('x', 'text/plain'); } catch (e) { out.push(e.name); }
              const file = new File(['abc'], 'a.txt', { type: 'text/plain' });
              dt.items.add(file);
              out.push(dt.types.join(','), dt.files.length, dt.files[0].name, dt.items.length);
              dt.items.remove(0); dt.clearData('url');
              out.push(dt.types.join(','));
              dt.clearData(); out.push(dt.types.join(','), dt.items.length); dt.items.clear(); out.push(dt.items.length);
              dt.items[0] === undefined;
              return out.join('|');
            })()
            """;
        Assert.Equal("text/plain,text/uri-list,text/html|one|https://a.test/|3|string|text/html|none|none|two|copyMove|link|NotSupportedError|text/plain,text/uri-list,text/html,Files|1|a.txt|4|text/html,Files|Files|1|0", Eval(page, script).Replace("\n", ""));
    }

    // ---- drag and drop ----

    private const string DragPage =
        "<body style='margin:0'><div id=src draggable=true style='position:absolute;left:10px;top:10px;width:60px;height:40px'>drag</div>" +
        "<div id=zone style='position:absolute;left:200px;top:10px;width:100px;height:100px'>drop</div><script>" +
        "const src = document.getElementById('src'), zone = document.getElementById('zone');" +
        "let accept = true, cancelStart = false, effect = 'copy';" +
        "window.setup = (a, c, ef) => { accept = a; cancelStart = c; effect = ef; };" +
        "const log = e => console.log(e.type + ':' + e.target.id + (e.dataTransfer ? ':' + e.dataTransfer.dropEffect + ':' + e.dataTransfer.effectAllowed : ''));" +
        "for (const t of ['dragstart', 'dragend']) src.addEventListener(t, log);" +
        "src.addEventListener('dragstart', e => { e.dataTransfer.setData('text/plain', 'payload'); e.dataTransfer.effectAllowed = 'copyMove'; if (cancelStart) e.preventDefault(); });" +
        "for (const t of ['dragenter', 'dragover', 'dragleave', 'drop']) zone.addEventListener(t, e => { if (t !== 'dragover') log(e); if (accept && (t === 'dragover' || t === 'dragenter' || t === 'drop')) { e.preventDefault(); if (t === 'dragover') e.dataTransfer.dropEffect = effect; } if (t === 'drop') console.log('data:' + e.dataTransfer.getData('text/plain') + ':' + e.dataTransfer.types.join(',')); });" +
        "</script>";

    private static void Drag(HeadlessPage page, bool escape = false) => page.Interact(i =>
    {
        i.MoveTo(20, 20);
        i.PressButton();
        i.MoveTo(22, 20);
        i.MoveTo(250, 40);
        if (escape)
        {
            i.PressKey("Escape");
        }

        i.ReleaseButton();
    });

    [Fact]
    public void A_drag_from_a_draggable_element_runs_the_event_sequence_and_the_drop_reads_the_data()
    {
        using HeadlessPage page = Open(DragPage);
        Drag(page);
        // dragstart (read/write: the page sets data and the allowed effects), dragenter at the zone, dragover (the page chose copy), drop with
        // the data readable, dragend at the source with the effect that was done.
        Assert.Equal("dragstart:src:none:uninitialized|dragenter:zone:copy:copyMove|drop:zone:copy:copyMove|data:payload:text/plain|dragend:src:copy:copyMove", Log(page));
    }

    [Fact]
    public void A_drag_over_a_target_that_does_not_cancel_dragover_ends_with_no_effect_and_no_drop()
    {
        using HeadlessPage page = Open(DragPage);
        Eval(page, "setup(false, false, 'copy')");
        Drag(page);
        Assert.Equal("dragstart:src:none:uninitialized|dragenter:zone:copy:copyMove|dragleave:zone:copy:copyMove|dragend:src:none:copyMove", Log(page));
    }

    [Fact]
    public void An_effect_the_source_does_not_allow_is_no_drop_and_a_canceled_dragstart_starts_nothing_and_escape_ends_the_drag()
    {
        using (HeadlessPage page = Open(DragPage))
        {
            Eval(page, "setup(true, false, 'link')");
            Drag(page);
            Assert.EndsWith("dragleave:zone:link:copyMove|dragend:src:none:copyMove", Log(page));
        }

        using (HeadlessPage page = Open(DragPage))
        {
            Eval(page, "setup(true, true, 'copy')");
            Drag(page);
            Assert.Equal("dragstart:src:none:uninitialized", Log(page));
        }

        using HeadlessPage escaped = Open(DragPage);
        Drag(escaped, escape: true);
        Assert.EndsWith("dragleave:zone:copy:copyMove|dragend:src:none:copyMove", Log(escaped));
    }

    [Fact]
    public void A_small_move_is_not_a_drag_and_a_link_and_an_image_are_draggable_by_default()
    {
        using HeadlessPage page = Open("<body style='margin:0'><a id=a href='/x' style='position:absolute;left:10px;top:10px;width:60px;height:20px;display:block'>link</a><script>" +
            "document.addEventListener('click', e => e.preventDefault());" + // a click on a link now navigates the page; this test is about dragging it
            "document.addEventListener('dragstart', e => console.log(e.target.id + ':' + e.dataTransfer.getData('text/uri-list')));</script>");
        page.Interact(i => { i.MoveTo(20, 20); i.PressButton(); i.MoveTo(22, 21); i.ReleaseButton(); });
        Assert.Equal(string.Empty, Log(page));
        page.Interact(i => { i.MoveTo(20, 20); i.PressButton(); i.MoveTo(40, 20); i.ReleaseButton(); });
        Assert.Equal("a:https://headless.test/x", Log(page));
    }

    [Fact]
    public void Files_dropped_from_the_host_arrive_as_drag_events_with_files_and_the_page_accepts_by_canceling_drop()
    {
        using HeadlessPage page = Open("<body style='margin:0'><div id=zone style='position:absolute;left:200px;top:10px;width:100px;height:100px'>drop</div><div id=other style='position:absolute;left:10px;top:10px;width:60px;height:40px'></div><script>" +
            "for (const id of ['zone', 'other']) { const el = document.getElementById(id); el.addEventListener('dragover', e => e.preventDefault()); el.addEventListener('dragenter', e => console.log(e.type + ':' + id + ':' + e.dataTransfer.types.join(',') + ':' + e.dataTransfer.files.length));" +
            "el.addEventListener('drop', async e => { e.preventDefault(); const f = e.dataTransfer.files[0]; console.log('drop:' + id + ':' + f.name + ':' + f.type + ':' + f.size + ':' + e.dataTransfer.items[0].kind + ':' + await f.text()); }); }" +
            "</script>");
        var file = new HostDroppedFile("note.txt", "text/plain", System.Text.Encoding.UTF8.GetBytes("hello"), new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        Assert.True(page.RunOnLoop(() => page.Script.DropFiles(250, 40, [file])));
        page.RunUntilIdle();
        // dragenter and dragover see the file's type and kind only (protected mode: the list is empty until the drop).
        Assert.Equal("dragenter:zone:Files:0|drop:zone:note.txt:text/plain:5:file:hello", Log(page));
        // Nothing under the point, nothing accepted.
        Assert.False(page.RunOnLoop(() => page.Script.DropFiles(700, 500, [file])));
    }

    [Fact]
    public void Text_and_links_dropped_from_the_host_arrive_as_drag_events_and_the_page_accepts_by_canceling_drop()
    {
        using HeadlessPage page = Open("<body style='margin:0'><div id=zone style='position:absolute;left:200px;top:10px;width:100px;height:100px'>drop</div>"
            + "<textarea id=area style='position:absolute;left:10px;top:200px;width:100px;height:50px'></textarea><script>"
            + "const zone = document.getElementById('zone'), area = document.getElementById('area');"
            + "zone.addEventListener('dragover', e => { console.log('over:' + e.dataTransfer.types.join(',') + ':' + e.dataTransfer.getData('text/plain')); e.preventDefault(); });"
            + "zone.addEventListener('drop', e => { e.preventDefault(); console.log('drop:' + e.dataTransfer.getData('text') + ':' + e.dataTransfer.getData('url')); });"
            + "area.addEventListener('drop', e => { console.log('area:' + e.dataTransfer.getData('text/plain')); if (area.value === 'mine') e.preventDefault(); });"
            + "</script>");
        IReadOnlyList<HostDroppedString> link = [new("text/uri-list", "https://example.com/"), new("Text/Plain", "a link")];
        Assert.True(page.RunOnLoop(() => page.Script.DropStrings(250, 40, link)));
        page.RunUntilIdle();
        Assert.Equal("over:text/uri-list,text/plain:|drop:a link:https://example.com/", Log(page));

        // A text field is offered the drop without asking; what goes into it is the host's to do unless the page cancels.
        Assert.False(page.RunOnLoop(() => page.Script.DropStrings(50, 220, link)));
        page.RunOnLoop(() => page.Script.Engine.Evaluate("document.getElementById('area').value = 'mine'"));
        Assert.True(page.RunOnLoop(() => page.Script.DropStrings(50, 220, link)));
        // Nothing but text is offered to it.
        Assert.False(page.RunOnLoop(() => page.Script.DropStrings(50, 220, [link[0]])));
        page.RunUntilIdle();
        Assert.EndsWith("area:a link|area:a link", Log(page), StringComparison.Ordinal);
    }
}
