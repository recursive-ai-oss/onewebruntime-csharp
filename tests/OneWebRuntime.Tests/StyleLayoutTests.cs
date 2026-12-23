using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;
using Node = RecursiveAI.OneHtml.Node;

namespace RecursiveAI.OneWebRuntime.Tests;

// getComputedStyle reads the styles of a layout that keeps them, and answers as it does with styles of its own.
public sealed class StyleLayoutTests
{
    private const string Html = "<!doctype html><style id=s>:root{--x:root} p{color:red} p::before{content:\"b\";color:lime} #n{display:none;color:blue}</style>"
        + "<p id=p>x</p><div id=n><span id=c>y</span></div><div id=h></div>";

    private const string Reads = """
        const out = [], s = document.getElementById('s'), p = document.getElementById('p');
        const read = (e, name, pseudo) => { try { out.push(getComputedStyle(e, pseudo).getPropertyValue(name)); } catch (x) { out.push('ERR ' + x.message); } };
        document.body.offsetWidth;
        read(p, 'color'); read(p, '--x'); read(p, 'content', '::before'); read(p, 'color', '::before');
        read(document.getElementById('n'), 'display'); read(document.getElementById('c'), 'color');
        p.setAttribute('style', 'color: blue; --x: own'); read(p, 'color'); read(p, '--x');
        p.removeAttribute('style'); s.textContent += 'p { color: green }'; read(p, 'color');
        const added = document.head.appendChild(document.createElement('style')); added.textContent = 'p { color: black }'; read(p, 'color');
        added.sheet.insertRule('p { color: white }', 1); read(p, 'color');
        const adopted = new CSSStyleSheet(); adopted.replaceSync('p { color: yellow }'); document.adoptedStyleSheets = [adopted]; read(p, 'color');
        const root = document.getElementById('h').attachShadow({ mode: 'open' });
        root.innerHTML = '<style>span { color: teal }</style><span>z</span>'; read(root.querySelector('span'), 'color');
        const gone = document.createElement('p'); read(gone, 'color');
        document.body.appendChild(gone); read(gone, 'color'); gone.remove(); read(gone, 'color');
        out.join('|')
        """;

    private const string Expected = "rgb(255, 0, 0)|root|\"b\"|rgb(0, 255, 0)|none|rgb(0, 0, 255)|rgb(0, 0, 255)|own|rgb(0, 128, 0)|rgb(0, 0, 0)"
        + "|rgb(255, 255, 255)|rgb(255, 255, 0)|rgb(0, 128, 128)||rgb(255, 255, 0)|";

    private static (Env Env, FakeFactory? Factory) Open(bool withLayout)
    {
        FakeFactory? factory = withLayout ? new FakeFactory() : null;
        var env = new Env(MutableDocument.Parse(Html), layout: factory);
        env.Page.Dom!.MakeCurrent();
        return (env, factory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Script_sees_the_same_styles_whoever_computes_them(bool withLayout)
    {
        (Env env, FakeFactory? factory) = Open(withLayout);
        Assert.Equal(Expected, env.Page.Engine.Evaluate(Reads).AsString);
        if (factory is null)
        {
            Assert.True(env.Page.Dom!.Styles.OwnStylePasses > 0);
        }
        else
        {
            // The layout was made before the first read: the document never styled itself.
            Assert.Equal(0, env.Page.Dom!.Styles.OwnStylePasses);
            Assert.True(factory.Layout!.Reads > 0);
        }
    }

    [Fact]
    public void Registered_properties_are_computed_by_the_document_itself()
    {
        (Env env, _) = Open(withLayout: true);
        Assert.Equal("7px", env.Page.Engine.Evaluate("""
            document.body.offsetWidth;
            CSS.registerProperty({ name: '--len', syntax: '<length>', inherits: false, initialValue: '7px' });
            getComputedStyle(document.getElementById('p')).getPropertyValue('--len')
            """).AsString);
        Assert.Equal(1, env.Page.Dom!.Styles.OwnStylePasses);
    }

    private sealed class FakeFactory : ILayoutProviderFactory
    {
        public FakeLayout? Layout { get; private set; }

        public ILayoutProvider Create(MutableDocument document, Uri documentUrl) => Layout = new FakeLayout(document);
    }

    // A layout with no boxes that keeps styles of its own, as a renderer does.
    private sealed class FakeLayout(MutableDocument document) : ILayoutProvider, IStyleLayout
    {
        public int Reads { get; private set; }

        public bool TryGetStyles(MutableNode element, out DocumentStyles styles, out Node node)
        {
            Reads++;
            if (document.HasPendingChanges)
            {
                document.Commit();
            }

            WorkingSnapshot snapshot = document.Snapshot();
            styles = DocumentStyles.Create(snapshot.Document, StyleContext.Default, document.CreateStyleSourceOptions(snapshot, new StyleSourceOptions()));
            node = snapshot.ToNode(element);
            return true;
        }

        public event Action? Changed { add { } remove { } }

        public double ViewportWidth => 800;
        public double ViewportHeight => 600;
        public double DevicePixelRatio => 1;
        public double ViewportScrollX => 0;
        public double ViewportScrollY => 0;
        public long Version => 0;
        public void UpdateStyleAndLayout() { }
        public void GetClientRects(MutableNode element, List<LayoutRect> into) => into.Clear();
        public LayoutRect GetBoundingClientRect(MutableNode element) => default;
        public bool HasBox(MutableNode element) => false;
        public MutableNode OffsetParent(MutableNode element) => default;
        public int OffsetLeft(MutableNode element) => 0;
        public int OffsetTop(MutableNode element) => 0;
        public int OffsetWidth(MutableNode element) => 0;
        public int OffsetHeight(MutableNode element) => 0;
        public int ClientLeft(MutableNode element) => 0;
        public int ClientTop(MutableNode element) => 0;
        public int ClientWidth(MutableNode element) => 0;
        public int ClientHeight(MutableNode element) => 0;
        public int ScrollWidth(MutableNode element) => 0;
        public int ScrollHeight(MutableNode element) => 0;
        public double ScrollLeft(MutableNode element) => 0;
        public double ScrollTop(MutableNode element) => 0;
        public bool ScrollTo(MutableNode element, double left, double top) => false;
        public bool ScrollViewportTo(double left, double top) => false;
        public bool ScrollIntoView(MutableNode element, ScrollAlignment block, ScrollAlignment inline) => false;
        public bool TryGetBoxMetrics(MutableNode element, out BoxMetrics metrics) { metrics = default; return false; }
        public bool TryGetResizeObservation(MutableNode element, out LayoutResizeObservation observation) { observation = default; return false; }
        public bool ComputeIntersection(MutableNode target, MutableNode root, in LayoutMargins rootMargin, in LayoutMargins scrollMargin, out LayoutIntersection result) { result = default; return false; }
        public bool CheckVisibility(MutableNode element, in LayoutVisibilityOptions options) => false;
        public string? GetResolvedValue(MutableNode element, string? pseudoElement, string property) => null;
        public int PendingScrollEventCount => 0;
        public int DispatchPendingScrollEvents() => 0;
        public MutableNode ElementFromPoint(double x, double y, MutableNode root) => default;
        public void ElementsFromPoint(double x, double y, List<MutableNode> into) => into.Clear();
        public bool CaretPositionFromPoint(double x, double y, out MutableNode node, out int offset) { node = default; offset = 0; return false; }
        public void Dispose() { }
    }
}
