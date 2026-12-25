using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>The named properties of a <c>form</c> (HTML §4.10.3), and what reading its other properties costs.</summary>
public sealed class FormNamedPropertyTests
{
    private static string Eval(Env env, string source) => env.Page.Engine.ToDisplayString(env.Page.Engine.Evaluate(source));

    private static Env Load(string body) => new(MutableDocument.Parse("<!DOCTYPE html><body>" + body));

    private static int Searches(Env env, string id = "f") => ((HTMLFormElement)env.Page.DocumentObject!.GetElementById(id)!).NameSearches;

    [Fact]
    public void Ordinary_properties_of_a_form_search_nothing()
    {
        var env = Load("<form id=f><input name=q><input id=go type=submit></form><p id=title></p>");
        Eval(env, "var f = document.getElementById('f');");
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal("function undefined object 2", Eval(env, "f.title; `${typeof f.getAttribute} ${f.nothing} ${typeof f.elements} ${f.length}`"));
            // The tree changes between the reads, as it does while a page runs.
            Eval(env, "f.appendChild(document.createElement('div')).textContent = 'x';");
        }

        Assert.Equal(0, Searches(env));
        Assert.Equal("q go true", Eval(env, "`${f.q.name} ${f.go.id} ${f.q === f.q}`"));
        Assert.Equal(2, Searches(env));
    }

    [Fact]
    public void Names_added_after_the_first_read_are_found()
    {
        var env = Load("<form id=f></form>");
        Assert.Equal("undefined", Eval(env, "var f = document.getElementById('f'); `${f.a}`"));
        Assert.Equal("INPUT INPUT INPUT IMG INPUT", Eval(env, """
            f.innerHTML = '<input name=a>';
            var made = document.createElement('input'); made.name = 'b'; f.appendChild(made);
            var outside = document.createElement('input'); document.body.appendChild(outside); outside.setAttribute('form', 'f'); outside.id = 'c';
            f.appendChild(document.createElement('img')).name = 'd';
            var other = document.implementation.createHTMLDocument(); other.body.innerHTML = '<div><input name=e></div>';
            f.appendChild(document.adoptNode(other.body.firstChild));
            [f.a, f.b, f.c, f.d, f.e].map(x => x.tagName).join(' ')
            """));
        Assert.Equal("INPUT", Eval(env, "var detached = document.createElement('form'); detached.innerHTML = '<input name=z>'; detached.z.tagName"));
        Assert.Equal("INPUT", Eval(env, "var host = document.body.appendChild(document.createElement('div')); var root = host.attachShadow({mode: 'open'}); root.innerHTML = '<form><input name=y></form>'; root.firstChild.y.tagName"));
    }

    [Fact]
    public void A_control_name_wins_over_a_built_in_and_several_are_a_list_in_tree_order()
    {
        var env = Load("<input form=f name=r type=radio value=0><form id=f><input name=r type=radio value=1><input name=action id=x><img name=r><img name=pic><img id=pic></form>");
        Assert.Equal("INPUT string", Eval(env, "var f = document.getElementById('f'); var a = f.action.tagName; f.querySelector('#x').remove(); `${a} ${typeof f.action}`"));
        Assert.Equal("2 0,1 IMG 2", Eval(env, "var r = f.r; `${r.length} ${Array.from(r, e => e.value)} ${f.pic[0].tagName} ${f.pic.length}`"));
        Assert.Equal("3", Eval(env, "f.appendChild(document.createElement('input')).name = 'r'; `${r.length}`"));
    }

    [Fact]
    public void Past_names_last_while_the_form_owns_the_element()
    {
        var env = Load("<form id=f><div id=d><input name=a></div></form><form id=g></form>");
        Assert.Equal("true true", Eval(env, "var f = document.getElementById('f'), input = f.a; input.name = 'b'; `${f.a === input} ${f.b === input}`"));
        Assert.Equal("b,a", Eval(env, "Object.getOwnPropertyNames(f).filter(n => n != '0') + ''"));
        // A move takes the element out of the form's tree first, so its owner is reset and the entries go (HTML §4.10.18.3).
        Assert.Equal("undefined true", Eval(env, "f.appendChild(input); `${f.a} ${f.b === input}`"));
        Assert.Equal("undefined", Eval(env, "g.appendChild(input); f.appendChild(input); input.name = 'c'; `${f.b}`"));
        Assert.Equal("true undefined", Eval(env, "var d = document.getElementById('d'); d.appendChild(input); var again = f.c; input.name = 'e'; var kept = f.c === again; d.remove(); `${kept} ${f.c}`"));
        Assert.Equal("undefined", Eval(env, "var h = document.getElementById('g'); h.appendChild(document.createElement('input')).name = 'n'; var n = h.n; n.name = 'm'; n.setAttribute('form', 'f'); `${h.n}`"));
    }
}
