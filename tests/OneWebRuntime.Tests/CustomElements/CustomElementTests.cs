using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>A C# autonomous custom element that writes its life to a log.</summary>
internal sealed class Probe : CustomElement
{
    [ThreadStatic]
    public static List<string>? Log;

    [ThreadStatic]
    public static TestDom? Dom;

    // Per thread like the log: tests in other classes run in parallel and would otherwise renumber the probes.
    [ThreadStatic]
    private static int s_next;
    private readonly string _name;

    public Probe()
    {
        _name = "p" + (++s_next);
        var node = TestDom.NodeOf(this);
        Log!.Add($"{_name}:ctor attrs={node.Attributes.Count} children={(node.FirstChild.IsNull ? 0 : 1)}");
    }

    public static void Begin(TestDom dom)
    {
        Log = [];
        Dom = dom;
        s_next = 0;
    }

    public static List<string> Take()
    {
        var copy = new List<string>(Log!);
        Log!.Clear();
        return copy;
    }

    protected override void OnConnected() => Log!.Add(_name + ":connected");

    protected override void OnDisconnected() => Log!.Add(_name + ":disconnected");

    protected override void OnAttributeChanged(string name, string? oldValue, string? newValue, string? namespaceUri) =>
        Log!.Add($"{_name}:attr {name} {oldValue ?? "null"}->{newValue ?? "null"}");
}

/// <summary>A customized built-in: a button with a lifecycle.</summary>
internal sealed class FancyButton : HTMLButtonElement, ICustomElement
{
    public FancyButton()
    {
        Probe.Log!.Add("fancy:ctor");
    }

    void ICustomElement.ConnectedCallback() => Probe.Log!.Add("fancy:connected");
}

/// <summary>A form-associated custom element.</summary>
internal sealed class Field : CustomElement
{
    public RecursiveAI.OneWebRuntime.Html.ElementInternals Internals { get; }

    public Field()
    {
        Internals = AttachInternals();
        Probe.Log!.Add("field:ctor");
    }

    protected override void OnFormAssociated(HTMLFormElement? form) => Probe.Log!.Add("field:form=" + (form is null ? "null" : "form"));

    protected override void OnFormDisabled(bool disabled) => Probe.Log!.Add("field:disabled=" + disabled);

    protected override void OnFormReset() => Probe.Log!.Add("field:reset");

    protected override void OnFormStateRestore(string? state, string mode) => Probe.Log!.Add($"field:restore {state} {mode}");
}

/// <summary>A class that constructs itself again from its own constructor.</summary>
internal sealed class Greedy : CustomElement
{
    public static CustomElementConstructor? Again;

    public Greedy()
    {
        Again!();
    }
}

public sealed class CustomElementTests
{
    private static TestDom NewDom(string html)
    {
        var dom = new TestDom(html);
        Probe.Begin(dom);
        return dom;
    }

    [Fact]
    public void Define_upgrades_existing_elements_in_tree_order_with_attributes_before_connected()
    {
        var dom = NewDom("<div id=r><x-p a=1></x-p><x-p b=2></x-p></div>");
        dom.Reactions(() => dom.Registry.Define("x-p", () => new Probe(), new CustomElementOptions { ObservedAttributes = ["a"] }));
        Assert.Equal(
            [
                "p1:ctor attrs=1 children=0", "p1:attr a null->1", "p1:connected",
                "p2:ctor attrs=1 children=0", "p2:connected",
            ],
            Probe.Take());
        Assert.IsType<Probe>(dom.TryGetElement(dom.Document.Root.GetElementById("r").FirstChild));
    }

    [Fact]
    public void CreateElement_constructs_synchronously_and_the_object_is_the_class()
    {
        var dom = NewDom("<div id=r></div>");
        dom.Registry.Define("x-p", () => new Probe());
        MutableNode made = default;
        dom.Reactions(() => made = dom.Document.CreateElement("x-p", ElementNamespace.Html));
        Assert.Equal(["p1:ctor attrs=0 children=0"], Probe.Take());
        Assert.IsType<Probe>(dom.GetElement(made));
        Assert.Equal(CustomElementState.Custom, dom.Document.CustomElements.GetState(made));
        // customElements.get(name)() makes another element of the class.
        var again = dom.Registry.Get("x-p")!();
        Assert.IsType<Probe>(again);
        Assert.NotSame(dom.GetElement(made), again);
    }

    [Fact]
    public void Markup_created_elements_are_upgraded_with_their_attributes_and_children_present()
    {
        var dom = NewDom("<div id=r></div>");
        dom.Registry.Define("x-p", () => new Probe(), new CustomElementOptions { ObservedAttributes = ["a"] });
        dom.Reactions(() => dom.Find("r").SetInnerHtml("<x-p a=1>text</x-p>"));
        Assert.Equal(["p1:ctor attrs=1 children=1", "p1:attr a null->1", "p1:connected"], Probe.Take());
    }

    [Fact]
    public void Insert_remove_and_attribute_reactions_run_in_spec_order()
    {
        var dom = NewDom("<div id=r></div>");
        dom.Registry.Define("x-p", () => new Probe(), new CustomElementOptions { ObservedAttributes = ["a", "b"] });
        MutableNode e = default;
        dom.Reactions(() => e = dom.Document.CreateElement("x-p", ElementNamespace.Html));
        Probe.Take();
        dom.Reactions(() => dom.Find("r").AppendChild(e));
        Assert.Equal(["p1:connected"], Probe.Take());
        dom.Reactions(() =>
        {
            e.SetAttribute("a", "1");
            e.SetAttribute("a", "1");
            e.SetAttribute("c", "ignored");
            e.RemoveAttribute("a");
        });
        Assert.Equal(["p1:attr a null->1", "p1:attr a 1->1", "p1:attr a 1->null"], Probe.Take());
        dom.Reactions(() => e.Remove());
        Assert.Equal(["p1:disconnected"], Probe.Take());
    }

    [Fact]
    public void Reactions_outside_a_bracket_wait_for_the_backup_queue_and_its_microtask()
    {
        var dom = NewDom("<div id=r></div>");
        dom.Registry.Define("x-p", () => new Probe());
        MutableNode e = default;
        dom.Reactions(() => e = dom.Document.CreateElement("x-p", ElementNamespace.Html));
        Probe.Take();
        dom.Find("r").AppendChild(e);
        Assert.Empty(Probe.Take());
        Assert.True(dom.HasPendingMicrotasks);
        dom.Run();
        Assert.Equal(["p1:connected"], Probe.Take());
        // The flag is lowered again: a later change asks for a new microtask.
        e.Remove();
        Assert.True(dom.HasPendingMicrotasks);
        dom.Run();
        Assert.Equal(["p1:disconnected"], Probe.Take());
    }

    [Fact]
    public void A_constructor_that_constructs_again_hits_the_already_constructed_marker()
    {
        var dom = NewDom("<x-g id=a></x-g>");
        Greedy.Again = () => dom.Registry.Get("x-g")!();
        dom.Reactions(() => dom.Registry.Define("x-g", () => new Greedy()));
        var a = dom.Find("a");
        Assert.Equal(CustomElementState.Failed, dom.Document.CustomElements.GetState(a));
        var error = Assert.IsType<RecursiveAI.OneHtml.Mutation.DomException>(Assert.Single(dom.Reported));
        Assert.Equal(DomExceptionKind.TypeError, error.Kind);
    }

    [Fact]
    public void An_upgrade_of_an_element_that_already_has_a_plain_object_fails_and_is_reported()
    {
        var dom = NewDom("<x-p id=a></x-p>");
        var plain = dom.GetElement(dom.Find("a"));
        dom.Reactions(() => dom.Registry.Define("x-p", () => new Probe()));
        Assert.Equal(CustomElementState.Failed, dom.Document.CustomElements.GetState(dom.Find("a")));
        Assert.Contains("already has an object", Assert.Single(dom.Reported).Message, StringComparison.Ordinal);
        Assert.Equal(typeof(HTMLElement), plain.GetType());
    }

    [Fact]
    public void Customized_built_ins_are_created_and_upgraded_through_the_is_value()
    {
        var dom = NewDom("<div id=r><button id=b is=fancy-button></button></div>");
        dom.Reactions(() => dom.Registry.Define("fancy-button", () => new FancyButton(), new CustomElementOptions { Extends = "button" }));
        Assert.Equal(["fancy:ctor", "fancy:connected"], Probe.Take());
        Assert.IsType<FancyButton>(dom.TryGetElement(dom.Find("b")));
        MutableNode made = default;
        dom.Reactions(() => made = dom.Document.CreateElement("button", ElementNamespace.Html, "fancy-button"));
        Assert.Equal(["fancy:ctor"], Probe.Take());
        Assert.IsType<FancyButton>(dom.GetElement(made));
        Assert.Equal("fancy-button", dom.Document.CustomElements.GetIsValue(made));
    }

    [Fact]
    public void Define_runs_the_specifications_checks_and_translates_them_to_dom_exceptions()
    {
        var dom = NewDom("<div></div>");
        var bad = Assert.Throws<DomException>(() => dom.Registry.Define("nodash", () => new Probe()));
        Assert.Equal("SyntaxError", bad.Name);
        dom.Registry.Define("x-p", () => new Probe());
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => dom.Registry.Define("x-q", () => new Probe())).Name);
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => dom.Registry.Define("x-p", () => new Greedy())).Name);
        Assert.Equal("x-p", dom.Registry.GetName(dom.Registry.Get("x-p")!));
        Assert.Null(dom.Registry.Get("x-none"));
    }

    [Fact]
    public async System.Threading.Tasks.Task WhenDefined_completes_on_define_and_faults_for_invalid_names()
    {
        var dom = NewDom("<div></div>");
        var pending = dom.Registry.WhenDefined("x-p");
        Assert.False(pending.IsCompleted);
        dom.Registry.Define("x-p", () => new Probe());
        var constructor = await pending;
        Assert.Same(dom.Registry.Get("x-p"), constructor);
        Assert.True(dom.Registry.WhenDefined("x-p").IsCompletedSuccessfully);
        var invalid = await Assert.ThrowsAsync<DomException>(() => dom.Registry.WhenDefined("bad"));
        Assert.Equal("SyntaxError", invalid.Name);
    }

    [Fact]
    public void Upgrade_upgrades_a_detached_subtree()
    {
        var dom = NewDom("<div id=r></div>");
        var tree = dom.Document.ParseFragment("<x-p></x-p>", dom.Find("r"), false);
        dom.Registry.Define("x-p", () => new Probe());
        Assert.Empty(Probe.Take());
        // The tree is a fragment root; upgrade wants an element object for it.
        var host = dom.Document.CreateElement("div");
        dom.Reactions(() => host.AppendChild(tree));
        dom.GetElement(host);
        dom.Reactions(() => dom.Registry.Upgrade(dom.GetElement(host)));
        Assert.Equal(["p1:ctor attrs=0 children=0"], Probe.Take());
    }

    [Fact]
    public void A_form_associated_element_gets_internals_value_validity_and_states()
    {
        var dom = NewDom("<form id=f></form><x-f id=a form=f></x-f>");
        dom.Reactions(() => dom.Registry.Define("x-f", () => new Field(), new CustomElementOptions { FormAssociated = true }));
        Assert.Equal(["field:ctor", "field:form=form"], Probe.Take());
        var field = Assert.IsType<Field>(dom.TryGetElement(dom.Find("a")));
        var internals = field.Internals;
        var fired = new List<string>();
        dom.DocumentObject.On("invalid", e => fired.Add(e.Type + "@" + ((RecursiveAI.OneWebRuntime.Dom.Element)e.Target!).Id), new AddEventListenerOptions { Capture = true });

        Assert.True(internals.WillValidate);
        Assert.True(internals.Validity.Valid);
        Assert.Equal(string.Empty, internals.ValidationMessage);
        internals.SetFormValue("v", "s");
        Assert.Equal("v", internals.FormValue);
        Assert.Equal("s", internals.FormState);
        internals.SetFormValue("only");
        Assert.Equal("only", internals.FormState);

        internals.SetValidity(new ValidityStateFlags { ValueMissing = true }, "required");
        Assert.True(internals.Validity.ValueMissing);
        Assert.False(internals.Validity.Valid);
        Assert.Equal("required", internals.ValidationMessage);
        Assert.False(internals.CheckValidity());
        Assert.Equal(["invalid@a"], fired);
        internals.SetValidity(null, null, null);
        Assert.True(internals.CheckValidity());
        // A flag with an empty message is a TypeError, which the platform boundary maps to ArgumentException.
        Assert.Throws<ArgumentException>(() => internals.SetValidity(new ValidityStateFlags { TooLong = true }, "", null));

        // :state() sees the set after the next commit.
        internals.States.Add("checked");
        Assert.True(internals.States.Has("checked"));
        Assert.Equal(1u, internals.States.Size);
        dom.Document.Commit();
        var match = dom.Document.Snapshot().Document.Root.QuerySelectorAll("x-f:state(checked)");
        Assert.Single(match);
        Assert.Empty(dom.Document.Snapshot().Document.Root.QuerySelectorAll("x-f:state(other)"));
        internals.States.Delete("checked");
        dom.Document.Commit();
        Assert.Empty(dom.Document.Snapshot().Document.Root.QuerySelectorAll("x-f:state(checked)"));
    }

    [Fact]
    public void Form_callbacks_follow_ownership_disabled_reset_and_restore()
    {
        var dom = NewDom("<form id=f></form><fieldset id=fs></fieldset>");
        dom.Registry.Define("x-f", () => new Field(), new CustomElementOptions { FormAssociated = true });
        MutableNode a = default;
        dom.Reactions(() => a = dom.Document.CreateElement("x-f", ElementNamespace.Html));
        Probe.Take();
        dom.Reactions(() => dom.Find("f").AppendChild(a));
        Assert.Equal(["field:form=form"], Probe.Take());
        dom.Reactions(() => a.SetAttribute("disabled", ""));
        Assert.Equal(["field:disabled=True"], Probe.Take());
        dom.Reactions(() => dom.Document.CustomElements.ResetForm(dom.Find("f")));
        Assert.Equal(["field:reset"], Probe.Take());
        dom.Reactions(() => dom.Document.CustomElements.EnqueueFormStateRestore(a, "saved", "restore"));
        Assert.Equal(["field:restore saved restore"], Probe.Take());
    }

    [Fact]
    public void Internals_are_refused_for_a_class_that_is_not_form_associated_and_after_the_first_call()
    {
        var dom = NewDom("<x-p id=a></x-p>");
        dom.Registry.Define("x-p", () => new Probe(), new CustomElementOptions { DisableInternals = true });
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => dom.GetElement(dom.Find("a")).AttachInternals()).Name);

        var other = NewDom("<x-f id=a></x-f>");
        other.Registry.Define("x-f", () => new Field());
        var field = Assert.IsType<Field>(other.TryGetElement(other.Find("a")));
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => field.AttachInternals()).Name);
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => field.Internals.Validity).Name);
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => field.Internals.CheckValidity()).Name);
    }

    [Fact]
    public void A_form_associated_element_takes_part_in_form_elements_validation_and_entries()
    {
        var dom = NewDom("<form id=f><x-f id=a name=n></x-f><fieldset id=fs disabled><x-f id=b name=m></x-f></fieldset></form>");
        dom.Reactions(() => dom.Registry.Define("x-f", () => new Field(), new CustomElementOptions { FormAssociated = true }));
        _ = Probe.Take();
        var form = (HTMLFormElement)dom.DocumentObject.GetElementById("f")!;
        var a = Assert.IsType<Field>(dom.TryGetElement(dom.Find("a")));
        var b = Assert.IsType<Field>(dom.TryGetElement(dom.Find("b")));
        Assert.Equal(3u, form.Length); // a, the fieldset, b

        a.Internals.SetFormValue("va");
        b.Internals.SetFormValue("vb");
        var entries = form.ConstructEntryList(null);
        Assert.Equal(["n=va"], entries!.Snapshot().Select(e => e.Key + "=" + e.Value.As2()));

        Assert.True(form.CheckValidity());
        a.Internals.SetValidity(new ValidityStateFlags { ValueMissing = true }, "needed");
        var invalid = new List<string>();
        dom.DocumentObject.On("invalid", e => invalid.Add(((RecursiveAI.OneWebRuntime.Dom.Element)e.Target!).Id), new AddEventListenerOptions { Capture = true });
        Assert.False(form.CheckValidity());
        Assert.Equal(["a"], invalid);
        Assert.Equal("needed", a.Internals.ValidationMessage);
        // The disabled field is barred from validation even when invalid.
        b.Internals.SetValidity(new ValidityStateFlags { ValueMissing = true }, "needed");
        Assert.False(b.Internals.WillValidate);
        invalid.Clear();
        Assert.False(form.CheckValidity());
        Assert.Equal(["a"], invalid);
    }

    [Fact]
    public void Labels_are_the_label_elements_that_label_the_control_in_tree_order()
    {
        var dom = NewDom("<label id=l1 for=a>one</label><label id=l2><x-f id=a></x-f></label><label id=l3 for=other></label><x-f id=other></x-f>");
        dom.Reactions(() => dom.Registry.Define("x-f", () => new Field(), new CustomElementOptions { FormAssociated = true }));
        var field = Assert.IsType<Field>(dom.TryGetElement(dom.Find("a")));
        var list = field.Internals.Labels;
        Assert.Equal(2u, list.Length);
        Assert.Equal(["l1", "l2"], Enumerable.Range(0, (int)list.Length).Select(i => ((RecursiveAI.OneWebRuntime.Dom.Element)list[(uint)i]!).Id));
    }

    [Fact]
    public void The_shadow_root_is_available_to_internals_only_when_the_class_attached_it()
    {
        var dom = NewDom("<x-p id=a></x-p>");
        // Attached before any definition: not available to the class's internals even after the upgrade.
        dom.Find("a").AttachShadow(new RecursiveAI.OneHtml.Mutation.ShadowRootInit(RecursiveAI.OneHtml.ShadowRootMode.Closed));
        Assert.False(dom.Host.ShadowIsAvailableToInternals(dom.Find("a")));
        dom.Registry.Define("x-p", () => new Probe());
        Assert.False(dom.Host.ShadowIsAvailableToInternals(dom.Find("a")));
    }

    [Fact]
    public void Constructor_exceptions_are_reported_and_the_element_fails()
    {
        var dom = NewDom("<div id=r></div>");
        CustomElementConstructor thrower = () => throw new InvalidOperationException("nope");
        dom.Registry.Define("x-t", thrower);
        MutableNode made = default;
        dom.Reactions(() => made = dom.Document.CreateElement("x-t", ElementNamespace.Html));
        Assert.Equal(CustomElementState.Failed, dom.Document.CustomElements.GetState(made));
        Assert.Equal("nope", Assert.Single(dom.Reported).Message);
    }
}
