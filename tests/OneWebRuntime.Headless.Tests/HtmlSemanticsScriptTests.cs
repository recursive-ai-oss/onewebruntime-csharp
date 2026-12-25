using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// HTML semantics through script: innerText's rendered text collection, clamped and limited reflection, union conversion of objects,
// popover and dialog lifecycle. Each page logs with console.log.
public sealed class HtmlSemanticsScriptTests
{
    private static string Run(string body)
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body>" + body);
        page.RunUntilIdle();
        return string.Join("|", page.Console.Select(m => m.Text));
    }

    [Fact]
    public void InnerText_follows_blocks_breaks_and_collapsed_white_space()
    {
        string log = Run("""
            <div id=a>  one   two <b> three</b><p>para</p>tail<br>x<span style="display:none">gone</span></div>
            <div id=b style="white-space:pre">a  b
            c</div>
            <div id=c style="display:none">hidden text</div>
            <div id=d style="text-transform:uppercase">up <i>low</i></div>
            <script>
            console.log(JSON.stringify(a.innerText));
            console.log(JSON.stringify(b.innerText));
            console.log(JSON.stringify(c.innerText));
            console.log(JSON.stringify(d.innerText));
            </script>
            """);
        Assert.Equal("\"one two three\\n\\npara\\n\\ntail\\nx\"|\"a  b\\nc\"|\"hidden text\"|\"UP LOW\"", log);
    }

    [Fact]
    public void Document_URL_follows_the_loaded_address_and_hidden_accepts_any_object()
    {
        string log = Run("""
            <div id=a></div>
            <script>
            console.log(document.URL === location.href, document.documentURI === document.URL);
            a.hidden = {}; console.log(a.hidden, a.getAttribute('hidden'));
            </script>
            """);
        Assert.StartsWith("true true|", log);
    }

    [Theory]
    [InlineData("d.remove()")]
    [InlineData("wrap.remove()")]
    [InlineData("wrap.innerHTML = ''")]
    [InlineData("wrap.replaceWith(document.createElement('span'))")]
    [InlineData("other.append(d)")]
    public void A_removed_modal_dialog_leaves_the_page_usable(string removal)
    {
        string log = Run($$"""
            <button id=b style="position:absolute;left:10px;top:10px;width:80px;height:30px">b</button><div id=wrap></div><div id=other></div>
            <script>
            const d = document.createElement('dialog'); wrap.append(d); d.showModal();
            {{removal}};
            console.log(document.elementFromPoint(20, 20).id, d.matches(':modal'), d.open);
            b.focus(); console.log(document.activeElement.id);
            other.append(d);
            try { d.showModal(); console.log('shown'); } catch (e) { console.log(e.name); }
            console.log(document.elementFromPoint(20, 20).id);
            </script>
            """);
        Assert.Equal("b false true|b|InvalidStateError|b", log);
    }

    [Fact]
    public void Clamped_unsigned_reflection_clamps_and_defaults()
    {
        string log = Run("""
            <script>
            const td = document.createElement('td');
            td.colSpan = 2000; console.log(td.colSpan, td.getAttribute('colspan'));
            td.colSpan = 0; console.log(td.colSpan, td.getAttribute('colspan'));
            td.setAttribute('colspan', 'x'); console.log(td.colSpan);
            </script>
            """);
        Assert.Equal("1000 2000|1 0|1", log);
    }

    [Fact]
    public void Popover_attribute_removal_hides_it_and_toggle_events_fire_as_tasks()
    {
        string log = Run("""
            <div id=p popover>x</div>
            <script>
            p.addEventListener('toggle', e => console.log('toggle', e.newState));
            p.showPopover();
            console.log(p.matches(':popover-open'));
            p.removeAttribute('popover');
            console.log(p.matches(':popover-open'));
            </script>
            """);
        Assert.StartsWith("true|false", log);
    }

    [Fact]
    public void CloseWatcher_requestClose_fires_cancel_then_close_and_Escape_asks_the_newest_item_of_the_one_stack()
    {
        using HeadlessPage page = Pages.Open("""
            <!doctype html><body><dialog id=d>x</dialog>
            <script>
            const w = new CloseWatcher();
            w.oncancel = () => console.log('cancel');
            w.onclose = () => console.log('close');
            w.requestClose();
            let refuse = true;
            const v = new CloseWatcher();
            v.oncancel = e => { console.log('v-cancel'); if (refuse) { refuse = false; e.preventDefault(); } };
            v.onclose = () => console.log('v-close');
            // The dialog opens after the watcher, so a close request goes to the dialog first, then to the watcher.
            d.showModal();
            d.onclose = () => console.log('dialog-closed');
            </script>
            """);
        page.RunUntilIdle();
        for (int i = 0; i < 3; i++)
        {
            page.Interact(input => input.PressKey("Escape"));
            page.RunUntilIdle();
        }
        Assert.Equal("cancel|close|dialog-closed|v-cancel|v-cancel|v-close", string.Join("|", page.Console.Select(m => m.Text)));
    }

    [Fact]
    public void A_range_value_set_by_script_moves_the_renderers_thumb_so_the_next_key_steps_from_it()
    {
        using HeadlessPage page = Pages.Open("""
            <!doctype html><body><input id=r type=range min=0 max=10 value=5>
            <script>r.value = 3; r.focus(); r.addEventListener('input', () => console.log('input', r.value));
            // A value set while the control is detached (as a template-driven component does) reaches the renderer when it is inserted.
            const d = document.createElement('input'); d.type = 'range'; d.min = 0; d.max = 10; d.id = 'd'; d.value = 7;
            d.addEventListener('input', () => console.log('detached', d.value));
            document.body.append(d);</script>
            """);
        page.RunUntilIdle();
        page.Interact(input => input.PressKey("ArrowRight"));
        page.Interact(input => input.PressKey("Tab"));
        page.Interact(input => input.PressKey("ArrowRight"));
        page.RunUntilIdle();
        // The renderer stepped from the script's 3 and 7, not from its own midpoint.
        Assert.Equal("input 4|detached 8", string.Join("|", page.Console.Select(m => m.Text)));
    }

    [Fact]
    public void Computed_border_width_is_the_declared_width_when_the_style_is_not_none()
    {
        string log = Run("""
            <div id=a style="border: 2px solid red"></div><div id=b style="border-top: 3px none red"></div><div id=c style="border-left: thick solid"></div>
            <script>
            const t = (el, side) => getComputedStyle(el).getPropertyValue('border-' + side + '-width');
            console.log(t(a, 'top'), t(b, 'top'), t(c, 'left'));
            </script>
            """);
        Assert.Equal("2px 0px 5px", log);
    }

    [Fact]
    public void Computed_colours_of_every_colour_property_are_written_as_rgb()
    {
        string log = Run("""
            <style>:root { --k: hsl(142.1 76.2% 36.3%); }
            #a { border: solid 1px red; border-top-color: var(--k); outline-color: hsl(0 100% 50%); caret-color: hsl(120 100% 25% / 50%); accent-color: hsl(240 100% 50%); text-decoration-color: var(--k); }</style>
            <div id=a>a</div>
            <script>
            const s = getComputedStyle(a);
            console.log(s.borderTopColor, s.outlineColor, s.caretColor, s.accentColor, s.textDecorationColor);
            </script>
            """);
        Assert.Equal("rgb(22, 163, 74) rgb(255, 0, 0) rgba(0, 128, 0, 0.5) rgb(0, 0, 255) rgb(22, 163, 74)", log);
    }

    [Fact]
    public void A_bare_zero_set_on_a_size_property_is_written_with_its_unit()
    {
        string log = Run("""
            <div id=a></div><div id=b></div>
            <script>
            a.style.height = '0'; a.style.setProperty('width', '0'); a.style.backgroundPosition = '0 0'; b.style.minWidth = '0';
            console.log(a.getAttribute('style'), '|', b.getAttribute('style'), '|', a.style.height);
            </script>
            """);
        Assert.Equal("height: 0px; width: 0px; background-position: 0px 0px; | min-width: 0px; | 0px", log);
    }

    [Fact]
    public void Inline_style_numbers_keep_six_significant_digits_and_zero_lengths_keep_their_unit_in_functions()
    {
        string log = Run("""
            <div id=a></div>
            <script>
            a.style.left = '16px'; a.style.top = '892.8125000000001px'; a.style.width = '32.38963984375px'; a.style.height = '1234567px'; a.style.opacity = '0.123456789';
            a.style.transform = 'translate(0, 0) rotate(0)'; a.style.boxShadow = '0 0 0 red'; a.style.flex = '1 1 0'; a.style.setProperty('--n', '1.23456789');
            console.log(a.getAttribute('style'));
            </script>
            """);
        Assert.Equal("left: 16px; top: 892.812px; width: 32.3896px; height: 1.23457e+06px; opacity: 0.123457; transform: translate(0px, 0px) rotate(0deg); box-shadow: red 0px 0px 0px; flex: 1 1 0px; --n: 1.23456789;", log);
    }

    [Fact]
    public void Numbers_are_read_to_seven_decimals_and_written_as_chrome_does_and_shadows_flex_translate_follow_its_forms()
    {
        string log = Run("""
            <div id=a></div>
            <script>
            const f = (p, v) => { a.removeAttribute('style'); a.style.setProperty(p, v); return a.getAttribute('style') || 'invalid'; };
            console.log([f('margin-left', '0.000123456789px'), f('height', '1234567px'), f('height', '999999.5px'), f('width', '0.00001234px'), f('width', '12.50px'),
              f('box-shadow', 'inset 0 0 0 0 red, 1px 2px blue'), f('text-shadow', '0 0 red'), f('flex', '0 0'), f('flex', '2'), f('flex', 'none'), f('translate', '0 0'),
              f('translate', '1px 0'), f('border-spacing', '0 0'), f('border-spacing', '1px 2px'), f('rotate', '0'), f('rotate', '0deg')].join(' | '));
            </script>
            """);
        Assert.Equal("margin-left: 0.0001234px; | height: 1.23457e+06px; | height: 1e+06px; | width: 1.23e-05px; | width: 12.5px; | box-shadow: red 0px 0px 0px 0px inset, blue 1px 2px; | "
            + "text-shadow: red 0px 0px; | flex: 0 0 0%; | flex: 2 1 0%; | flex: 0 0 auto; | translate: 0px; | translate: 1px; | border-spacing: 0px; | border-spacing: 1px 2px; | invalid | rotate: 0deg;", log);
    }

    [Fact]
    public void Dialog_closedby_reflects_and_defaults_by_modality()
    {
        string log = Run("""
            <dialog id=d></dialog>
            <script>
            console.log(d.closedBy);
            d.showModal(); console.log(d.closedBy);
            d.close(); d.closedBy = 'any'; console.log(d.getAttribute('closedby'), d.closedBy);
            d.closedBy = 'bogus'; console.log(d.closedBy);
            </script>
            """);
        Assert.Equal("none|closerequest|any any|none", log);
    }

    [Fact]
    public void Dataset_only_exposes_data_attributes_and_camel_cased_names()
    {
        string log = Run("""
            <div id=a aria-label=x data-foo-bar=1 data-Baz=2></div>
            <script>
            console.log(a.dataset.label, 'label' in a.dataset, a.dataset.fooBar, 'foo-bar' in a.dataset, a.dataset['foo-bar'], 'Baz' in a.dataset);
            </script>
            """);
        Assert.Equal("undefined false 1 false undefined false", log);
    }

    [Fact]
    public void Dialog_removing_open_runs_the_closing_cleanup_and_close_event()
    {
        string log = Run("""
            <dialog id=d>x</dialog>
            <script>
            d.addEventListener('close', () => console.log('close'));
            d.showModal();
            d.removeAttribute('open');
            console.log(d.matches(':modal'));
            </script>
            """);
        Assert.Equal("false|close", log);
    }

    [Fact]
    public void ShowModal_ignores_a_dialog_opened_removed_or_made_a_popover_by_beforetoggle()
    {
        string log = Run("""
            <dialog id=d>x</dialog>
            <script>
            const d = document.getElementById('d');
            d.addEventListener('beforetoggle', () => d.remove(), {once: true});
            d.showModal();
            console.log(d.open);
            document.body.prepend(d);
            d.addEventListener('beforetoggle', () => d.showModal(), {once: true});
            d.showModal();
            console.log(d.open, d.matches(':modal'));
            </script>
            """);
        Assert.Equal("false|true true", log);
    }

    [Fact]
    public void Dialog_form_submission_returns_the_submitter_value_attribute_only()
    {
        string log = Run("""
            <dialog id=d><form method=dialog><button id=b value=sushi>x</button></form></dialog>
            <script>
            d.returnValue = 'initial'; d.showModal(); b.click();
            console.log(d.open, d.returnValue);
            d.showModal(); b.removeAttribute('value'); b.click();
            console.log(d.open, d.returnValue);
            </script>
            """);
        Assert.Equal("false sushi|false sushi", log);
    }

    [Fact]
    public void TabIndex_is_minus_one_for_a_second_summary_and_a_delegating_host()
    {
        string log = Run("""
            <details open><summary id=s1>a</summary><summary id=s2>b</summary></details>
            <div id=h></div>
            <script>
            h.attachShadow({mode: 'open', delegatesFocus: true});
            console.log(s1.tabIndex, s2.tabIndex, h.tabIndex);
            </script>
            """);
        Assert.Equal("0 -1 -1", log);
    }

    [Fact]
    public void Script_inserted_by_script_reports_its_fetch_result_while_the_page_runs()
    {
        var files = new MapResolver();
        files.Add("/ok.js", "console.log('ran');");
        using HeadlessPage page = Pages.Open(files, """
            <!doctype html><body><script>
            const i = document.createElement('script'); i.textContent = "console.log('inline')"; document.body.appendChild(i);
            for (const src of ['/ok.js', '/missing.js']) {
              const s = document.createElement('script');
              s.onload = () => console.log('load ' + src);
              s.onerror = () => console.log('error ' + src);
              s.src = src;
              document.body.appendChild(s);
            }
            </script>
            """);
        page.RunUntilIdle();
        var log = page.Console.Select(m => m.Text).ToList();
        Assert.Contains("inline", log);
        Assert.Contains("ran", log);
        Assert.Contains("load /ok.js", log);
        Assert.Contains("error /missing.js", log);
    }

    [Fact]
    public void An_empty_modal_dialog_does_not_leave_focus_behind_it()
    {
        // HTML "focus fixup": what the modal dialog makes inert loses focus, and closing gives it back.
        string log = Run("""
            <button id=b>open</button><dialog id=d>text only</dialog>
            <script>b.focus(); d.showModal(); console.log(document.activeElement === b); d.close(); console.log(document.activeElement === b);</script>
            """);
        Assert.Equal("false|true", log);
    }

    [Fact]
    public void A_noscript_element_is_not_drawn()
    {
        // HTML §15.3.1: where scripting is enabled noscript is display: none, so its fallback takes no room.
        string log = Run("""
            <body><noscript>Please turn scripts on</noscript>
            <script>const n = document.querySelector('noscript'); console.log(n.getClientRects().length, n.offsetHeight);</script>
            """);
        Assert.Equal("0 0", log);
    }

    [Fact]
    public void Showing_a_modal_dialog_inside_a_shadow_tree_focuses_the_first_focusable_slotted_or_delegated_area()
    {
        // HTML §6.6.4 focus delegate over the flat tree: the dialog is in a shadow tree and the controls are its host's light children, reached through
        // a slot; the second host delegates focus to the button in its own shadow tree.
        string log = Run("""
            <x-box id=a><span slot=head>title</span><x-btn id=b></x-btn></x-box>
            <script>
            class Btn extends HTMLElement { constructor() { super(); this.attachShadow({mode: 'open', delegatesFocus: true}).innerHTML = '<button id=inner>go</button>'; } }
            customElements.define('x-btn', Btn);
            class Box extends HTMLElement { constructor() { super(); this.attachShadow({mode: 'open'}).innerHTML = '<dialog><slot name=head></slot><div><slot></slot></div></dialog>'; } }
            customElements.define('x-box', Box);
            const d = a.shadowRoot.querySelector('dialog');
            d.showModal();
            const host = document.activeElement; console.log(host.localName + '#' + host.id, host.shadowRoot ? host.shadowRoot.activeElement && host.shadowRoot.activeElement.id : '-');
            </script>
            """);
        Assert.Equal("x-btn#b inner", log);
    }

    [Fact]
    public void A_form_associated_custom_element_fires_invalid_when_its_internals_check_validity()
    {
        // HTML §4.10.18.3 constraint validation: checkValidity() fires a cancelable invalid event at an element that is suffering from a constraint.
        string log = Run("""
            <x-f id=f></x-f>
            <script>
            class F extends HTMLElement {
              static formAssociated = true;
              constructor() { super(); this.i = this.attachInternals(); }
            }
            customElements.define('x-f', F);
            f.i.setValidity({valueMissing: true}, 'needed');
            f.addEventListener('invalid', (e) => console.log('invalid', e.cancelable, e.target.id, e.isTrusted));
            console.log(f.i.checkValidity(), f.i.reportValidity(), f.i.validity.valueMissing, f.i.validationMessage);
            </script>
            """);
        Assert.Equal("invalid true f true|invalid true f true|false false true needed", log);
    }
}
