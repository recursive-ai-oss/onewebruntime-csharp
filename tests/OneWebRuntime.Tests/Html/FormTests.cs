using System;
using System.Linq;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.HtmlBehaviour;

public sealed class FormTests
{
    private static string[] Ids(HTMLCollection c)
    {
        var ids = new string[c.Length];
        for (uint i = 0; i < c.Length; i++)
        {
            ids[i] = c[i]!.Id;
        }
        return ids;
    }

    [Fact]
    public void Form_owner_elements_and_named_getter()
    {
        var (d, _, _) = HtmlFixture.Make("<form id=f><input id=a name=a><fieldset id=fs><button id=b name=b></button></fieldset><input type=image id=img name=im></form><input id=o form=f name=a><input id=none name=n><textarea id=ta form=nope></textarea>");
        var f = d.Get<HTMLFormElement>("f");
        Assert.Equal(["a", "fs", "b", "o"], Ids(f.Elements));
        Assert.Equal(4u, f.Length);
        Assert.Same(f, d.Get<HTMLInputElement>("o").Form);
        Assert.Null(d.Get<HTMLInputElement>("none").Form);
        Assert.Null(d.Get<HTMLTextAreaElement>("ta").Form);
        Assert.Same(d.GetElementById("b"), f["b"].As2());
        var radios = f["a"].As1();
        Assert.Equal(2u, radios.Length);
        Assert.Same(d.GetElementById("fs"), f[1u]);
    }

    [Fact]
    public void Disabled_fieldset_disables_descendants_except_in_the_first_legend()
    {
        var (d, _, _) = HtmlFixture.Make("<fieldset id=fs disabled><legend><input id=in1></legend><input id=in2><legend><input id=in3></legend></fieldset>");
        Assert.True(d.Get<HTMLInputElement>("in1").WillValidate);
        Assert.False(d.Get<HTMLInputElement>("in2").WillValidate);
        Assert.False(d.Get<HTMLInputElement>("in3").WillValidate);
        d.Get<HTMLFieldSetElement>("fs").Disabled = false;
        Assert.True(d.Get<HTMLInputElement>("in2").WillValidate);
    }

    [Theory]
    [InlineData("text", "a\r\nb\nc", "abc")]
    [InlineData("url", "  http://x.test \n", "http://x.test")]
    [InlineData("email", "  a@b.test ", "a@b.test")]
    [InlineData("number", "12abc", "")]
    [InlineData("number", "-1.5e3", "-1.5e3")]
    [InlineData("color", "#ABCDEF", "#abcdef")]
    [InlineData("color", "red", "#000000")]
    [InlineData("date", "2020-02-30", "")]
    [InlineData("date", "2020-02-29", "2020-02-29")]
    [InlineData("week", "2020-W53", "2020-W53")]
    [InlineData("week", "2021-W53", "")]
    [InlineData("time", "13:05:00", "13:05:00")]
    [InlineData("datetime-local", "2020-02-29 13:05:00", "2020-02-29T13:05")]
    [InlineData("range", "abc", "50")]
    [InlineData("range", "500", "100")]
    public void Value_sanitization_by_type(string type, string set, string expected)
    {
        var (d, _, _) = HtmlFixture.Make($"<input id=i type={type}>");
        var i = d.Get<HTMLInputElement>("i");
        i.Value = set;
        Assert.Equal(expected, i.Value);
    }

    [Fact]
    public void Email_multiple_trims_each_address()
    {
        var (d, _, _) = HtmlFixture.Make("<input id=i type=email multiple>");
        var i = d.Get<HTMLInputElement>("i");
        i.Value = " a@b.test , c@d.test ";
        Assert.Equal("a@b.test,c@d.test", i.Value);
        Assert.False(i.Validity.TypeMismatch);
    }

    [Fact]
    public void Value_modes_and_the_dirty_flag()
    {
        var (d, _, _) = HtmlFixture.Make("<input id=t value=a><input id=h type=hidden value=h><input id=c type=checkbox><input id=s type=submit>");
        var t = d.Get<HTMLInputElement>("t");
        Assert.Equal("a", t.Value);
        t.SetAttribute("value", "b");
        Assert.Equal("b", t.Value);
        t.Value = "typed";
        t.SetAttribute("value", "c");
        Assert.Equal("typed", t.Value);
        Assert.Equal("c", t.DefaultValue);
        d.Get<HTMLInputElement>("h").Value = "z";
        Assert.Equal("z", d.GetElementById("h")!.GetAttribute("value"));
        Assert.Equal("on", d.Get<HTMLInputElement>("c").Value);
        d.Get<HTMLInputElement>("t").Type = "hidden";
        Assert.Equal("c", t.GetAttribute("value"));
    }

    [Fact]
    public void Checkedness_dirty_flag_radio_group_and_click()
    {
        var (d, _, _) = HtmlFixture.Make("<form><input id=r1 type=radio name=g checked><input id=r2 type=radio name=g></form><input id=c type=checkbox checked>");
        var r1 = d.Get<HTMLInputElement>("r1");
        var r2 = d.Get<HTMLInputElement>("r2");
        Assert.True(r1.Checked);
        r2.Checked = true;
        Assert.False(r1.Checked);
        Assert.True(r1.DefaultChecked);
        var c = d.Get<HTMLInputElement>("c");
        var log = c.Log("input", "change");
        c.Click();
        Assert.False(c.Checked);
        Assert.Equal(["input@c", "change@c"], log);
        c.Checked = true;
        c.RemoveAttribute("checked");
        Assert.True(c.Checked);
        c.Click();
        Assert.False(c.Checked);
        c.Click();
        Assert.True(c.Checked);
    }

    [Fact]
    public void Value_as_number_and_date()
    {
        var (d, _, _) = HtmlFixture.Make("<input id=n type=number><input id=dt type=date value=2020-02-29><input id=m type=month value=1970-03><input id=w type=week value=2020-W01><input id=t type=time value=01:30><input id=txt>");
        var n = d.Get<HTMLInputElement>("n");
        Assert.True(double.IsNaN(n.ValueAsNumber));
        n.ValueAsNumber = 1.5;
        Assert.Equal("1.5", n.Value);
        n.ValueAsNumber = double.NaN;
        Assert.Equal(string.Empty, n.Value);
        Assert.Equal(1582934400000.0, d.Get<HTMLInputElement>("dt").ValueAsNumber);
        Assert.Equal(new DateTimeOffset(2020, 2, 29, 0, 0, 0, TimeSpan.Zero), d.Get<HTMLInputElement>("dt").ValueAsDate);
        Assert.Equal(2.0, d.Get<HTMLInputElement>("m").ValueAsNumber);
        Assert.Equal(new DateTimeOffset(1970, 3, 1, 0, 0, 0, TimeSpan.Zero), d.Get<HTMLInputElement>("m").ValueAsDate);
        Assert.Equal(new DateTimeOffset(2019, 12, 30, 0, 0, 0, TimeSpan.Zero), d.Get<HTMLInputElement>("w").ValueAsDate);
        Assert.Equal(5400000.0, d.Get<HTMLInputElement>("t").ValueAsNumber);
        d.Get<HTMLInputElement>("dt").ValueAsDate = new DateTimeOffset(2021, 1, 5, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("2021-01-05", d.Get<HTMLInputElement>("dt").Value);
        d.Get<HTMLInputElement>("w").ValueAsNumber = 1609718400000.0;
        Assert.Equal("2021-W01", d.Get<HTMLInputElement>("w").Value);
        Assert.Equal("InvalidStateError", ((Action)(() => d.Get<HTMLInputElement>("txt").ValueAsNumber = 1)).Name());
        Assert.Null(d.Get<HTMLInputElement>("txt").ValueAsDate);
    }

    [Fact]
    public void Step_up_and_down()
    {
        var (d, _, _) = HtmlFixture.Make("<input id=a type=number value=5 step=2 min=0 max=10><input id=b type=number value=0.1 step=0.1><input id=c type=date value=2020-02-28><input id=e type=number step=any><input id=f type=range value=9 max=10>");
        var a = d.Get<HTMLInputElement>("a");
        a.StepUp(1);
        Assert.Equal("6", a.Value);
        a.StepUp(3);
        Assert.Equal("10", a.Value);
        a.StepDown(2);
        Assert.Equal("6", a.Value);
        a.Value = "5";
        a.StepDown(1);
        Assert.Equal("4", a.Value);
        var b = d.Get<HTMLInputElement>("b");
        b.StepUp(2);
        Assert.Equal("0.3", b.Value);
        var c = d.Get<HTMLInputElement>("c");
        c.StepUp(2);
        Assert.Equal("2020-03-01", c.Value);
        Assert.Equal("InvalidStateError", ((Action)(() => d.Get<HTMLInputElement>("e").StepUp(1))).Name());
        d.Get<HTMLInputElement>("f").StepUp(5);
        Assert.Equal("10", d.Get<HTMLInputElement>("f").Value);
    }

    [Fact]
    public void Selection_apis_by_type()
    {
        var (d, _, _) = HtmlFixture.Make("<input id=t value=hello><input id=e type=email value=a@b.test><textarea id=ta>world</textarea>");
        var t = d.Get<HTMLInputElement>("t");
        Assert.Equal(5u, t.SelectionStart);
        t.SetSelectionRange(1, 3, "backward");
        Assert.Equal((1u, 3u, "backward"), (t.SelectionStart!.Value, t.SelectionEnd!.Value, t.SelectionDirection));
        t.SetRangeText("XYZ", 1, 3, SelectionMode.Select);
        Assert.Equal("hXYZlo", t.Value);
        Assert.Equal((1u, 4u), (t.SelectionStart!.Value, t.SelectionEnd!.Value));
        t.SelectionStart = 10;
        Assert.Equal((6u, 6u), (t.SelectionStart!.Value, t.SelectionEnd!.Value));
        t.Select();
        Assert.Equal((0u, 6u), (t.SelectionStart!.Value, t.SelectionEnd!.Value));
        var e = d.Get<HTMLInputElement>("e");
        Assert.Null(e.SelectionStart);
        Assert.Equal("InvalidStateError", ((Action)(() => e.SetSelectionRange(0, 1, null))).Name());
        Assert.Equal("IndexSizeError", ((Action)(() => t.SetRangeText("a", 3, 1, SelectionMode.Preserve))).Name());
        var ta = d.Get<HTMLTextAreaElement>("ta");
        Assert.Equal("world", ta.Value);
        ta.Value = "a\r\nb";
        Assert.Equal("a\nb", ta.Value);
        Assert.Equal(3u, ta.TextLength);
        Assert.Equal("world", ta.DefaultValue);
    }

    [Fact]
    public void Select_and_option_model()
    {
        var (d, _, _) = HtmlFixture.Make("<select id=s><option id=o1 value=a>A</option><optgroup disabled><option id=o2 selected>B  b</option></optgroup><option id=o3 value=c>C</option></select><select id=m multiple><option>1<option selected>2<option selected>3</select>");
        var s = d.Get<HTMLSelectElement>("s");
        Assert.Equal(3u, s.Length);
        Assert.Equal(1, s.SelectedIndex);
        Assert.Equal("B b", s.Value);
        Assert.Equal("select-one", s.Type);
        s.Value = "c";
        Assert.Equal(2, s.SelectedIndex);
        Assert.False(d.Get<HTMLOptionElement>("o2").Selected);
        d.Get<HTMLOptionElement>("o1").Selected = true;
        Assert.Equal(0, s.SelectedIndex);
        Assert.Equal(1u, s.SelectedOptions.Length);
        s.SelectedIndex = -1;
        Assert.Equal(-1, s.SelectedIndex);
        Assert.Equal(2, d.Get<HTMLOptionElement>("o3").Index);
        var m = d.Get<HTMLSelectElement>("m");
        Assert.Equal(2u, m.SelectedOptions.Length);
        Assert.Equal("select-multiple", m.Type);
        s.Add(new Union<HTMLOptionElement, HTMLOptGroupElement>(HTMLOptionElement.Create(d, "D", "dv")), null);
        Assert.Equal(4u, s.Length);
        Assert.Equal("dv", s.Item(3)!.Value);
        s.Remove(0);
        Assert.Equal(3u, s.Length);
        s.Length = 1;
        Assert.Equal(1u, s.Length);
        Assert.Equal("NotFoundError", ((Action)(() => s.Add(new Union<HTMLOptionElement, HTMLOptGroupElement>(HTMLOptionElement.Create(d)), new Union<HTMLElement, int>(d.Get<HTMLSelectElement>("m"))))).Name());
    }

    [Fact]
    public void Option_checked_follows_selectedness_set_by_script()
    {
        var (d, _, _) = HtmlFixture.Make("<select id=s><option id=a value=a>A<option id=b value=b selected>B<option id=c value=c>C</select><select id=m multiple><option id=m1>1<option id=m2>2</select>");
        var s = d.Get<HTMLSelectElement>("s");
        string Ids(string sel) { var l = d.QuerySelectorAll(sel); return string.Join(",", Enumerable.Range(0, (int)l.Length).Select(i => ((Element)l.Item((uint)i)!).Id)); }
        string Checked() => Ids("#s option:checked");
        Assert.Equal("b", Checked());
        s.Value = "c";
        Assert.Equal("c", Checked());
        s.SelectedIndex = 0;
        Assert.Equal("a", Checked());
        d.Get<HTMLOptionElement>("b").Selected = true;
        Assert.Equal("b", Checked());
        d.Get<HTMLOptionElement>("m1").Selected = true;
        d.Get<HTMLOptionElement>("m2").Selected = true;
        Assert.Equal("m1,m2", Ids("#m option:checked"));
        d.Get<HTMLOptionElement>("m1").Selected = false;
        Assert.Equal("m2", Ids("#m option:checked"));
    }

    [Fact]
    public void Drop_down_select_selects_the_first_enabled_option()
    {
        var (d, _, _) = HtmlFixture.Make("<select id=s><option disabled>x<option>y</select>");
        Assert.Equal(1, d.Get<HTMLSelectElement>("s").SelectedIndex);
    }

    [Fact]
    public void Constraint_validation_flags_and_the_invalid_event()
    {
        var (d, _, _) = HtmlFixture.Make("<form id=f><input id=a required><input id=b type=email value=nope><input id=c pattern='[0-9]+' value=x1><input id=n type=number min=5 max=10 step=2 value=4><input id=n2 type=number min=5 max=10 step=2 value=7><input id=ok value=fine></form><textarea id=t required></textarea><input id=ro required readonly><input id=h type=hidden required>");
        Assert.True(d.Get<HTMLInputElement>("a").Validity.ValueMissing);
        Assert.True(d.Get<HTMLInputElement>("b").Validity.TypeMismatch);
        Assert.True(d.Get<HTMLInputElement>("c").Validity.PatternMismatch);
        var n = d.Get<HTMLInputElement>("n").Validity;
        Assert.True(n.RangeUnderflow);
        Assert.True(n.StepMismatch);
        Assert.False(d.Get<HTMLInputElement>("n2").Validity.StepMismatch);
        Assert.True(d.Get<HTMLTextAreaElement>("t").Validity.ValueMissing);
        Assert.False(d.Get<HTMLInputElement>("ro").WillValidate);
        Assert.False(d.Get<HTMLInputElement>("h").WillValidate);
        Assert.True(d.Get<HTMLInputElement>("ok").Validity.Valid);

        var a = d.Get<HTMLInputElement>("a");
        var log = a.Log("invalid");
        Assert.False(a.CheckValidity());
        Assert.Equal(["invalid@a"], log);
        a.SetCustomValidity("custom");
        Assert.True(a.Validity.CustomError);
        Assert.Equal("custom", a.ValidationMessage);
        a.SetCustomValidity(string.Empty);
        Assert.False(a.Validity.CustomError);
        a.Value = "x";
        Assert.True(a.CheckValidity());
        Assert.Equal(string.Empty, a.ValidationMessage);

        var f = d.Get<HTMLFormElement>("f");
        var order = new System.Collections.Generic.List<string>();
        foreach (var id in new[] { "b", "c", "n" })
        {
            d.GetElementById(id)!.On("invalid", e => order.Add(((Element)e.Target!).Id));
        }
        Assert.False(f.CheckValidity());
        Assert.Equal(["b", "c", "n"], order);
    }

    [Fact]
    public void Too_long_applies_only_to_user_edits()
    {
        var (d, _, _) = HtmlFixture.Make("<input id=i maxlength=3 minlength=2>");
        var i = d.Get<HTMLInputElement>("i");
        i.Value = "abcdef";
        Assert.False(i.Validity.TooLong);
        i.SetValueFromUser("abcdef");
        Assert.True(i.Validity.TooLong);
        i.SetValueFromUser("a");
        Assert.True(i.Validity.TooShort);
    }

    [Fact]
    public void RequestSubmit_validates_fires_submit_then_formdata_then_hands_off_the_submission()
    {
        var (d, _, forms) = HtmlFixture.Make("<form id=f action='/go' method=post><input name=a value=1><input type=checkbox name=c><input type=checkbox name=d checked value=v><select name=s><option>x<option selected>y</select><textarea name=t>l1\nl2</textarea><input type=text name=off value=z disabled><button id=go name=btn value=B type=submit></button><input type=submit id=other name=oth value=O></form>", head: "<base href='http://example.test/base/'>");
        var f = d.Get<HTMLFormElement>("f");
        var log = f.Log("submit", "formdata");
        f.RequestSubmit(d.Get<HTMLButtonElement>("go"));
        Assert.Equal(["submit@f", "formdata@f"], log);
        var s = Assert.Single(forms.Submissions);
        Assert.Equal("post", s.Method);
        Assert.Equal("http://example.test/go", s.Action);
        Assert.Equal("application/x-www-form-urlencoded", s.Enctype);
        Assert.Equal([("a", "1"), ("d", "v"), ("s", "y"), ("t", "l1\r\nl2"), ("btn", "B")], s.Entries.Select(e => (e.Key, e.Value.As2())).ToArray());
        Assert.Same(d.GetElementById("go"), s.Submitter);
    }

    [Fact]
    public void Canceled_submit_event_and_invalid_controls_stop_the_submission_and_submit_method_skips_the_event()
    {
        var (d, _, forms) = HtmlFixture.Make("<form id=f><input id=r name=r required></form>");
        var f = d.Get<HTMLFormElement>("f");
        var log = f.Log("submit", "formdata");
        f.RequestSubmit();
        Assert.Empty(forms.Submissions);
        Assert.Empty(log);
        d.Get<HTMLInputElement>("r").Value = "x";
        f.On("submit", e => e.PreventDefault());
        f.RequestSubmit();
        Assert.Empty(forms.Submissions);
        log.Clear();
        f.Submit();
        Assert.Single(forms.Submissions);
        Assert.Equal(["formdata@f"], log);
        f.NoValidate = true;
        d.Get<HTMLInputElement>("r").Value = string.Empty;
        Assert.Equal("NotFoundError", ((Action)(() => f.RequestSubmit(HTMLButtonElementIn(d)))).Name());
    }

    private static HTMLButtonElement HTMLButtonElementIn(Document d)
    {
        var b = (HTMLButtonElement)d.CreateElement("button", null);
        d.Body!.AppendChild(b);
        return b;
    }

    [Fact]
    public void Clicking_a_submit_button_submits_and_clicking_reset_resets()
    {
        var (d, _, forms) = HtmlFixture.Make("<form id=f><input id=i name=i value=a><input id=c type=checkbox checked><select id=s><option>1<option selected>2</select><button id=b>go</button><button id=rs type=reset>r</button></form>");
        d.Get<HTMLButtonElement>("b").Click();
        Assert.Single(forms.Submissions);
        var i = d.Get<HTMLInputElement>("i");
        i.Value = "changed";
        d.Get<HTMLInputElement>("c").Checked = false;
        d.Get<HTMLSelectElement>("s").SelectedIndex = 0;
        var resets = d.Get<HTMLFormElement>("f").Log("reset");
        d.Get<HTMLButtonElement>("rs").Click();
        Assert.Equal(["reset@f"], resets);
        Assert.Equal("a", i.Value);
        Assert.True(d.Get<HTMLInputElement>("c").Checked);
        Assert.Equal(1, d.Get<HTMLSelectElement>("s").SelectedIndex);
    }

    [Fact]
    public void Labels_stay_live_as_labels_for_ids_and_the_tree_change()
    {
        var (d, _, _) = HtmlFixture.Make("<div id=box><input id=a></div><label id=far for=b>far</label>");
        var input = d.Get<HTMLInputElement>("a");
        var labels = input.Labels!;
        var box = d.GetElementById("box")!;
        var far = d.Get<HTMLLabelElement>("far");
        string Now() => string.Join(" ", Enumerable.Range(0, (int)labels.Length).Select(i => ((Element)labels.Item((uint)i)!).Id));

        Assert.Equal("", Now());
        far.SetAttribute("for", "a");
        Assert.Equal("far", Now());
        input.Id = "b";
        Assert.Equal("", Now());
        input.Id = "a";

        // A label around the control, inserted later.
        var around = d.CreateElement("label");
        around.Id = "around";
        d.Body!.InsertBefore(around, box);
        around.AppendChild(box);
        Assert.Equal("around far", Now());

        // An earlier element with the same id takes the "for" label.
        var other = d.CreateElement("input");
        other.Id = "a";
        d.Body!.InsertBefore(other, around);
        Assert.Equal("around", Now());
        other.Remove();
        far.Remove();
        Assert.Equal("around", Now());

        // Detached, with a label at the root of the tree.
        around.Remove();
        Assert.Equal("around", Now());
        box.Remove();
        Assert.Equal("", Now());
    }

    [Fact]
    public void Labels_are_those_of_the_controls_own_shadow_tree()
    {
        var (d, _, _) = HtmlFixture.Make("<div id=host></div><label id=outer for=a>outer</label>");
        var shadow = d.GetElementById("host")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        shadow.InnerHTML = "<input id=a><label id=inner for=a>inner</label>";
        var input = (HTMLInputElement)shadow.GetElementById("a")!;
        var labels = input.Labels!;
        Assert.Equal(1u, labels.Length);
        Assert.Equal("inner", ((Element)labels.Item(0)!).Id);

        shadow.InnerHTML += "<label for=a>second</label>";
        input = (HTMLInputElement)shadow.GetElementById("a")!;
        Assert.Equal(2u, input.Labels!.Length);
        Assert.Equal(0u, labels.Length);
    }

    [Fact]
    public void Labels_follow_a_tree_that_moves_to_another_document()
    {
        var (d, _, _) = HtmlFixture.Make("<div></div>");
        var box = d.Implementation.CreateHTMLDocument().CreateElement("div");
        box.InnerHTML = "<label for=a>l</label><input id=a>";
        var input = (HTMLInputElement)box.LastChild!;
        var labels = input.Labels!;
        Assert.Equal(1u, labels.Length);

        d.Body!.AppendChild(box);
        Assert.Equal(1u, labels.Length);
        box.Remove();
        Assert.Same(labels, input.Labels);
        Assert.Equal(1u, labels.Length);
        ((Element)box.FirstChild!).Remove();
        Assert.Equal(0u, labels.Length);
    }

    [Fact]
    public void Labels_follow_a_shadow_tree_that_is_adopted()
    {
        var (d, _, _) = HtmlFixture.Make("<div></div>");
        var other = d.Implementation.CreateHTMLDocument();
        var host = other.CreateElement("div");
        var shadow = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        shadow.InnerHTML = "<input id=a><label for=a>l</label>";
        var input = (HTMLInputElement)shadow.GetElementById("a")!;
        var labels = input.Labels!;
        Assert.Equal(1u, labels.Length);

        d.AdoptNode(host);
        Assert.Same(labels, input.Labels);
        Assert.Equal(1u, labels.Length);
    }

    [Fact]
    public void Output_meter_progress_label_and_legend()
    {
        var (d, _, _) = HtmlFixture.Make("<form id=f><label id=l for=i>L</label><input id=i><label id=l2><input id=j></label><output id=o>x</output><fieldset><legend id=lg>t</legend></fieldset></form><meter id=m value=7 min=0 max=5 low=1 high=3></meter><progress id=p value=3 max=2></progress><progress id=p2></progress>");
        Assert.Same(d.GetElementById("i"), d.Get<HTMLLabelElement>("l").Control);
        Assert.Same(d.GetElementById("j"), d.Get<HTMLLabelElement>("l2").Control);
        Assert.Same(d.GetElementById("f"), d.Get<HTMLLabelElement>("l").Form);
        Assert.Equal(1u, d.Get<HTMLInputElement>("i").Labels!.Length);
        Assert.Same(d.GetElementById("f"), d.Get<HTMLLegendElement>("lg").Form);
        var o = d.Get<HTMLOutputElement>("o");
        o.Value = "y";
        Assert.Equal("y", o.TextContent);
        Assert.Equal("x", o.DefaultValue);
        d.Get<HTMLFormElement>("f").Reset();
        Assert.Equal("x", o.Value);
        var m = d.Get<HTMLMeterElement>("m");
        Assert.Equal((5.0, 1.0, 3.0, 2.5), (m.Value, m.Low, m.High, m.Optimum));
        Assert.Equal(2.0, d.Get<HTMLProgressElement>("p").Value);
        Assert.Equal(1.0, d.Get<HTMLProgressElement>("p").Position);
        Assert.Equal(-1.0, d.Get<HTMLProgressElement>("p2").Position);
    }

    [Fact]
    public void Formdata_listeners_edit_the_entry_list_that_is_submitted()
    {
        var (d, _, forms) = HtmlFixture.Make("<form id=f action=/go><input name=a value=1><input name=drop value=x><input type=file name=up><button id=go name=btn value=B></button></form>");
        var f = d.Get<HTMLFormElement>("f");
        f.AddEventListener("formdata", DomFixture.L(e =>
        {
            var data = ((FormDataEvent)e).FormData;
            data.Append("extra", "2");
            data.Delete("drop");
            data.Append("note", "l1\nl2");
        }));
        f.RequestSubmit(d.Get<HTMLButtonElement>("go"));
        var s = Assert.Single(forms.Submissions);
        Assert.Equal(["a", "up", "btn", "extra", "note"], s.Entries.Select(e => e.Key).ToArray());
        Assert.True(s.Entries[1].Value.Is1);
        Assert.Equal("", s.Entries[1].Value.As1().Name);
        Assert.Equal("l1\r\nl2", s.Entries[4].Value.As2());
    }

    [Fact]
    public void New_FormData_from_a_form_uses_its_entry_list_and_validates_the_submitter()
    {
        var (d, _, _) = HtmlFixture.Make("<form id=f><input name=a value=1><button id=go name=btn value=B></button><button id=plain type=button name=pl></button></form><form id=g><button id=other></button></form>");
        var f = d.Get<HTMLFormElement>("f");
        var plain = new Fetch.FormData(f);
        Assert.Equal(["1"], plain.GetAll("a").Select(v => v.As2()).ToArray());
        Assert.False(plain.Has("btn"));
        var withSubmitter = new Fetch.FormData(f, d.Get<HTMLButtonElement>("go"));
        Assert.Equal("B", withSubmitter.Get("btn")!.Value.As2());
        Assert.Throws<ArgumentException>(() => new Fetch.FormData(f, d.Get<HTMLButtonElement>("plain")));
        Assert.Equal("NotFoundError", Assert.Throws<DomException>(() => new Fetch.FormData(f, d.Get<HTMLButtonElement>("other"))).Name);
        // Constructing a FormData from the form inside its own formdata listener is an InvalidStateError.
        string? inner = null;
        f.AddEventListener("formdata", DomFixture.L(_ => inner = Assert.Throws<DomException>(() => new Fetch.FormData(f)).Name));
        _ = new Fetch.FormData(f);
        Assert.Equal("InvalidStateError", inner);
    }
}
