using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class WrapperRealmTests
{
    // Realms a host makes itself belong to no document, so nothing says they may share objects, whatever engine they are in.
    [Fact]
    public void Realms_of_a_host_keep_script_objects_of_their_own()
    {
        var engine = new ScriptEngine();
        var host = new WebHost();
        var first = new WebRealm(engine.MainRealm, Exposure.Window, host);
        var second = new WebRealm(engine.CreateRealm(), Exposure.Window, host);
        first.Install(RecursiveAI.OneWebRuntime.Dom.DomBindings.Group);
        second.Install(RecursiveAI.OneWebRuntime.Dom.DomBindings.Group);
        var element = new StubElement();

        JsObject one = first.Wrap(element).AsObject!;
        JsObject two = second.Wrap(element).AsObject!;

        Assert.NotSame(one, two);
        Assert.Same(one, first.Wrap(element).AsObject);
        Assert.Same(two, second.Wrap(element).AsObject);
    }

    // The node holds the script object, as in a page, so chains of them are not left to weak tables; a page that adopts the node lets it go.
    [Fact]
    public void A_host_realm_keeps_a_nodes_script_object_on_the_node_until_a_page_adopts_it()
    {
        var realms = new RealmHost<object>(new WebHost(), new BindingRegistry().Add(RecursiveAI.OneWebRuntime.Dom.DomBindings.Group));
        WebRealm first = realms.GetOrCreate(new object());
        var element = DomFixture.Make().Document.CreateElement("i");

        JsObject wrapper = first.Wrap(element).AsObject!;

        Assert.Same(wrapper, element.Wrapper);
        Assert.NotSame(wrapper, realms.GetOrCreate(new object()).Wrap(element).AsObject);
        Assert.Same(wrapper, element.Wrapper);

        var page = NewDocument().Page.Dom!;
        ((RecursiveAI.OneWebRuntime.Dom.Document)page.Wrap(page.Document.Root)!).AdoptNode(element);

        Assert.Null(element.Wrapper);
    }

    private sealed class Copied : RecursiveAI.OneWebRuntime.Dom.Element
    {
        public Copied Copy() => (Copied)MemberwiseClone();
    }

    private static Env NewDocument() => new(RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<body></body>"));

    // MemberwiseClone copies the object's reference to its script object, which stands for the original.
    [Fact]
    public void A_copy_of_an_object_gets_a_script_object_of_its_own()
    {
        var env = NewDocument();
        WebRealm realm = env.Page.Realm;
        var original = new Copied();
        JsObject one = realm.Wrap(original).AsObject!;
        Assert.Same(one, original.Wrapper);

        Copied copy = original.Copy();
        JsObject two = realm.Wrap(copy).AsObject!;

        Assert.NotSame(one, two);
        Assert.Same(copy, ((JsHostObject)two).Target);
        Assert.Same(two, realm.Wrap(copy).AsObject);
        Assert.Same(one, realm.Wrap(original).AsObject);
    }

    // The object refers to the first script object a document made for it and to no other, so one shared by many engines does not collect one
    // from each in itself, whatever a script does to them.
    [Fact]
    public void An_object_shared_by_many_engines_keeps_only_the_first_script_object()
    {
        var element = new StubElement();
        JsObject? first = null;
        for (int i = 0; i < 3; i++)
        {
            var env = NewDocument();
            WebRealm realm = env.Page.Realm;
            JsObject wrapper = realm.Wrap(element).AsObject!;
            first ??= wrapper;
            realm.Js.DefineData(realm.Js.Global, "e", JsValue.FromObject(wrapper));
            env.Script("Object.setPrototypeOf(e, null)");

            Assert.Same(wrapper, realm.Wrap(element).AsObject);
            Assert.Same(first, element.Wrapper);
        }
    }
}
