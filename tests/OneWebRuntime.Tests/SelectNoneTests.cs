using System;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Tests.HtmlBehaviour;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>A <c>select</c> that script set to have nothing selected stays so (HTML, the select element). The values are Chrome's.</summary>
public sealed class SelectNoneTests
{
    private const string Helpers = """
        const mk = (attrs = '') => {
          const s = document.createElement('select');
          for (const a of attrs.split(' ')) if (a) { const [k, v] = a.split('='); s.setAttribute(k, v || ''); }
          s.name = 's'; s.required = true;
          for (const o of ['a', 'b', 'c']) s.add(new Option(o));
          return s;
        };
        const form = () => document.body.appendChild(document.createElement('form'));
        const read = s => s.selectedIndex + '/' + s.value + '/' + s.selectedOptions.length + '/' + [...s.options].map(o => +o.selected).join('') + '/' + +s.validity.valueMissing
          + (s.form ? '/' + new FormData(s.form).getAll('s').join('+') : '') + (document.querySelector('option:checked') && !s.selectedOptions.length && s.isConnected ? '/:checked' : '');
        const ops = [
          s => { s.selectedIndex = -1; },
          s => { s.value = 'unknown'; },
        ];
        """;

    private static string Run(string body)
    {
        var env = new Env(MutableDocument.Parse("<!doctype html><body></body>"));
        env.Script(Helpers + "log([...ops].map(op => { document.body.innerHTML = ''; " + body + " }).join(' '));");
        return Assert.Single(env.Log);
    }

    public static TheoryData<string, string> Cases => new()
    {
        { "const s = mk(); op(s); return read(s);", "-1//0/000/1" },
        { "const s = mk(); s.selectedIndex; op(s); return read(s);", "-1//0/000/1" },
        { "const s = mk(); op(s); form().appendChild(s); const r = read(s); form().appendChild(s); return r + ',' + read(s);", "-1//0/000/1/,-1//0/000/1/" },
        { "const s = mk(); op(s); const d = document.createElement('div'); d.appendChild(s); form().appendChild(d); return read(s);", "-1//0/000/1/" },
        { "const s = mk(); form().appendChild(s); s.disabled = true; op(s); s.disabled = false; return read(s);", "-1//0/000/1/" },
        { "const s = mk(); form().appendChild(s); op(s); s.disabled = true; s.disabled = false; return read(s);", "-1//0/000/1/" },
        { "const s = mk(); op(s); s.options[0].disabled = true; s.options[0].disabled = false; return read(s);", "-1//0/000/1" },
        { "const s = mk(); op(s); s.options[1].selected = false; return read(s);", "-1//0/000/1" },
        { "const f = form(); f.innerHTML = '<select name=s required><option>a<option>b<optgroup><option>c'; const s = f.firstChild; op(s); document.body.appendChild(f); return read(s);", "-1//0/000/1/" },
        // Options that come or go ask for a reset, as does the form's.
        { "const s = mk(); op(s); s.add(new Option('d')); return read(s);", "0/a/1/1000/0" },
        { "const s = mk(); op(s); s.appendChild(new Option('d')); return read(s);", "0/a/1/1000/0" },
        { "const s = mk(); op(s); s.remove(0); return read(s);", "0/b/1/10/0" },
        { "const s = mk(); op(s); s.appendChild(s.firstChild); return read(s);", "0/b/1/100/0" },
        { "const s = mk(); const g = s.appendChild(document.createElement('optgroup')); g.appendChild(new Option('d')); g.remove(); op(s); s.appendChild(g); return read(s);", "0/a/1/1000/0" },
        { "const s = mk(); op(s); form().appendChild(s); s.innerHTML = '<option>x<option>y'; return read(s);", "0/x/1/10/0/x" },
        { "const s = mk(); const f = form(); f.appendChild(s); op(s); f.reset(); return read(s);", "0/a/1/100/0/a" },
        // A list box and a multiple select never pick an option by themselves.
        { "const s = mk('multiple'); op(s); s.add(new Option('d')); form().appendChild(s); return read(s);", "-1//0/0000/1/" },
        { "const s = mk('size=3'); const f = form(); f.appendChild(s); op(s); s.remove(0); f.reset(); return read(s);", "-1//0/00/1/" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Nothing_selected_lasts_until_options_change_or_the_form_is_reset(string body, string expected) =>
        Assert.Equal(expected + " " + expected, Run(body));

    [Fact]
    public void Unselecting_the_selected_option_of_a_drop_down_selects_the_first()
    {
        var env = new Env(MutableDocument.Parse("<!doctype html><body></body>"));
        env.Script(Helpers + "const s = mk(); s.selectedIndex = 1; s.options[1].selected = false; log(read(s));");
        Assert.Equal("0/a/1/100/0", Assert.Single(env.Log));
    }

    // The page's own markup, parsed before there was a script environment, and the C# members.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_parsed_select_keeps_nothing_selected_through_CSharp(int how)
    {
        var (d, _, _) = HtmlFixture.Make("<form id=f><select id=s name=s required><option>1<option>2</select></form><div id=to></div>");
        var select = d.Get<HTMLSelectElement>("s");
        Action none = how switch
        {
            0 => () => select.SelectedIndex = -1,
            1 => () => select.Value = "unknown",
            _ => () =>
            {
                select.SelectedIndex = -1;
                ((HTMLOptionElement)select.Item(1)!).Selected = false;
            },
        };
        none();
        d.GetElementById("to")!.AppendChild(d.GetElementById("f")!);

        Assert.Equal(-1, select.SelectedIndex);
        Assert.Equal(string.Empty, select.Value);
        Assert.Equal(0u, select.SelectedOptions.Length);
        Assert.True(select.Validity.ValueMissing);
        d.Get<HTMLFormElement>("f").Reset();
        Assert.Equal(0, select.SelectedIndex);
    }
}
