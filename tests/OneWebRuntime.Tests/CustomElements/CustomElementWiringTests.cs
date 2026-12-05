using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>A C# custom element for the wiring tests: it logs what happens to it.</summary>
internal sealed class Wired : CustomElement
{
    [ThreadStatic]
    public static List<string>? Log;

    public Wired()
    {
        Log!.Add("ctor attrs=" + MNode.Attributes.Count + " children=" + (MNode.FirstChild.IsNull ? 0 : 1));
    }

    protected override void OnConnected() => Log!.Add("connected");

    protected override void OnDisconnected() => Log!.Add("disconnected");

    protected override void OnAttributeChanged(string name, string? oldValue, string? newValue, string? namespaceUri) =>
        Log!.Add($"attr {name} {oldValue ?? "null"}->{newValue ?? "null"}");
}

/// <summary>A class whose constructor throws.</summary>
internal sealed class Broken : CustomElement
{
    public Broken() => throw new InvalidOperationException("broken constructor");
}

/// <summary>
/// A C# custom element on a real document: the window's registry, the document's own members, the real event loop draining the backup
/// element queue. Nothing here is stubbed.
/// </summary>
public sealed class CustomElementWiringTests
{
    private static (Env Env, Document Document, Element Root, Window Window) Page()
    {
        Wired.Log = [];
        var env = new Env(MutableDocument.Parse("<!doctype html><html><head></head><body><div id=r></div></body></html>"));
        var document = (Document)env.Page.Dom!.Wrap(env.Document!.Root)!;
        return (env, document, document.GetElementById("r")!, env.Page.WindowObject);
    }

    [Fact]
    public void The_window_and_every_element_share_the_documents_registry()
    {
        var (_, _, root, window) = Page();
        Assert.Same(window.CustomElements, window.CustomElements);
        Assert.Same(window.CustomElements, root.CustomElementRegistry);
    }

    [Fact]
    public void Markup_set_outside_a_bracket_is_upgraded_from_the_backup_queue_when_the_loop_runs_the_microtask()
    {
        var (env, _, root, window) = Page();
        window.CustomElements.Define("x-w", () => new Wired(), new CustomElementOptions { ObservedAttributes = ["a"] });

        // A change made to the mutable layer directly, outside any [CEReactions] bracket, queues its reactions on the backup element queue.
        root.MNode.SetInnerHtml("<x-w a=1>text</x-w>");
        Assert.Empty(Wired.Log!);
        env.Run();
        Assert.Equal(["ctor attrs=1 children=1", "attr a null->1", "connected"], Wired.Log);
        var made = Assert.IsType<Wired>(root.FirstChild);
        Assert.Same(made, root.FirstElementChild);
        Assert.NotSame(made, window.CustomElements.Get("x-w")!());
    }

    [Fact]
    public void CreateElement_runs_the_constructor_at_once_and_later_changes_react_in_order()
    {
        var (env, document, root, window) = Page();
        window.CustomElements.Define("x-w", () => new Wired(), new CustomElementOptions { ObservedAttributes = ["a"] });

        var el = Assert.IsType<Wired>(document.CreateElement("x-w"));
        Assert.Equal(["ctor attrs=0 children=0"], Wired.Log);
        Wired.Log!.Clear();

        // The public members with [CEReactions] bracket themselves, so each call's reactions have run when it returns.
        root.AppendChild(el);
        Assert.Equal(["connected"], Wired.Log);
        el.SetAttribute("a", "1");
        el.SetAttribute("b", "ignored");
        el.RemoveAttribute("a");
        el.Remove();
        Assert.Equal(["connected", "attr a null->1", "attr a 1->null", "disconnected"], Wired.Log);
        env.Run();
        Assert.Equal(4, Wired.Log.Count);
    }

    [Fact]
    public void A_C_sharp_innerHTML_set_upgrades_its_markup_before_it_returns()
    {
        var (_, _, root, window) = Page();
        window.CustomElements.Define("x-w", () => new Wired(), new CustomElementOptions { ObservedAttributes = ["a"] });
        root.InnerHTML = "<x-w a=1>text</x-w>";
        Assert.Equal(["ctor attrs=1 children=1", "attr a null->1", "connected"], Wired.Log);
    }

    [Fact]
    public void A_bracketed_call_runs_its_reactions_before_it_returns()
    {
        var (env, document, root, window) = Page();
        window.CustomElements.Define("x-w", () => new Wired());
        var el = (Wired)document.CreateElement("x-w");
        Wired.Log!.Clear();
        using (env.Page.Dom!.CustomElements!.EnterReactions())
        {
            root.AppendChild(el);
        }

        Assert.Equal(["connected"], Wired.Log);
        Assert.False(env.Page.Loop.Microtasks.IsPerformingCheckpoint);
    }

    [Fact]
    public void An_exception_from_a_constructor_is_reported_through_the_loop_and_the_element_fails()
    {
        var (env, document, _, window) = Page();
        window.CustomElements.Define("x-b", () => new Broken());
        var el = document.CreateElement("x-b");
        Assert.NotSame(typeof(Broken), el.GetType());
        Assert.Contains(env.Console.Messages, m => m.Level == Host.ConsoleLevel.Error && m.Text.Contains("broken constructor", StringComparison.Ordinal));
    }

    [Fact]
    public void Define_from_the_window_upgrades_elements_already_in_the_document()
    {
        var (env, _, root, window) = Page();
        root.InnerHTML = "<x-w></x-w><x-w></x-w>";
        env.Run();
        window.CustomElements.Define("x-w", () => new Wired());
        env.Run();
        Assert.Equal(["ctor attrs=0 children=0", "connected", "ctor attrs=0 children=0", "connected"], Wired.Log);
    }
}
