using System.Linq;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Lookups by name in an <c>HTMLCollection</c> of an unchanged tree do not search its members one by one.</summary>
public sealed class CollectionNameLookupTests
{
    private static string Eval(Env env, string source) => env.Page.Engine.ToDisplayString(env.Page.Engine.Evaluate(source));

    [Fact]
    public void Names_are_gathered_once_for_an_unchanged_tree_and_follow_changes()
    {
        var env = new Env(MutableDocument.Parse("<html><body><p id=a></p><p name=b></p><p id=b></p><p id=a></p></body></html>"));
        var collection = (LiveHtmlCollection)env.Page.DocumentObject!.GetElementsByTagName("p");
        var all = Enumerable.Range(0, 4).Select(i => collection.Item((uint)i)).ToArray();
        for (int i = 0; i < 5; i++)
        {
            Assert.Same(all[0], collection.NamedItem("a"));
            Assert.Same(all[1], collection.NamedItem("b"));
            Assert.Null(collection.NamedItem("length"));
        }

        Assert.Equal(1, collection.NameGathers);
        all[0]!.SetAttribute("id", "c");
        Assert.Same(all[3], collection.NamedItem("a"));
        Assert.Same(all[0], collection.NamedItem("c"));
        Eval(env, "document.querySelector('[name=b]').remove();");
        Assert.Same(all[2], collection.NamedItem("b"));
        Assert.Null(collection.NamedItem(""));
    }

    [Fact]
    public void A_name_the_prototype_chain_has_is_not_searched_for()
    {
        var env = new Env(MutableDocument.Parse("<!DOCTYPE html><body><p id=length></p><p id=item></p><p id=a></p></body>"));
        Assert.Equal("3 function object", Eval(env, "var c = document.getElementsByTagName('p'); `${c.length} ${typeof c.item} ${typeof c.a}`"));
        Assert.Equal("false false true", Eval(env, "`${Object.hasOwn(c, 'length')} ${Object.hasOwn(c, 'item')} ${Object.hasOwn(c, 'a')}`"));
        // A name the prototype gains or loses changes what is visible.
        Assert.Equal("1 p", Eval(env, "HTMLCollection.prototype.a = 1; var seen = c.a; delete HTMLCollection.prototype.a; `${seen} ${c.a.localName}`"));
        Assert.Equal("p", Eval(env, "Object.setPrototypeOf(c, null); c.item.localName"));
        Assert.Equal("null 1 x", Eval(env, "var s = localStorage; var before = s.getItem('length'); s.setItem('getItem', 'x'); `${before} ${s.length} ${Storage.prototype.getItem.call(s, 'getItem')}`"));
        Assert.Equal("function", Eval(env, "typeof localStorage.getItem"));
    }

    [Theory]
    [InlineData("<!DOCTYPE html>", "1 0 1 1")]
    [InlineData("", "2 1 1 1")]
    public void Class_names_match_by_token_and_without_case_in_quirks_mode(string doctype, string expected)
    {
        var env = new Env(MutableDocument.Parse(doctype + "<body><p class=' x\ty '></p><p class='X 1a.b'></p><svg><g class='s x-y'/></svg></body>"));
        Assert.Equal(expected, Eval(env, "var n = c => document.getElementsByClassName(c).length; `${n('x')} ${n('y X')} ${n('1a.b')} ${n('s x-y')}`"));
        Assert.Equal("0 0 1", Eval(env, "`${n('')} ${n('z'.repeat(2000))} ${document.body.firstElementChild.classList.add('z'.repeat(2000)), n('z'.repeat(2000))}`"));
    }
}
