using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Navigation;
using Document = RecursiveAI.OneWebRuntime.Dom.Document;

namespace RecursiveAI.OneWebRuntime.Html;

// The insertion, removal and attribute steps of iframe elements (HTML §4.8.5): a connected one has a child navigable. A document no
// navigable shows has no frames.
internal sealed class FrameElements : MutationHooks
{
    private readonly ScriptingContext _context;

    internal FrameElements(ScriptingContext context, MutableDocument document)
    {
        _context = context;
        document.AddMutationHooks(this, "iframe");
    }

    private Navigable? Navigable =>
        _context.Navigable is { } navigable && !_context.IsDiscarded && ReferenceEquals(navigable.ActiveContext, _context) ? navigable : null;

    public override void InsertionSteps(MutableNode inserted)
    {
        if (inserted.IsConnected && inserted.LocalName == "iframe" && inserted.Namespace == ElementNamespace.Html
            && Navigable is { } navigable && navigable.ChildFor(inserted) is null && navigable.CreateChild(inserted) is { } child)
        {
            navigable.FramesChanged();
            child.ProcessAttributes(initial: true);
        }
    }

    public override void RemovingSteps(MutableNode removed, MutableNode oldParent) => Navigable?.ChildFor(removed)?.Destroy();

    public override void AttributeChangeSteps(MutableNode element, string localName, AttributeNamespace ns, string? oldValue, string? value)
    {
        if (ns == AttributeNamespace.None && (localName == "srcdoc" || (localName == "src" && element.GetAttribute("srcdoc") is null))
            && Navigable?.ChildFor(element) is { } child)
        {
            child.ProcessAttributes(initial: false);
        }
    }
}

public partial class HTMLIFrameElement
{
    private Navigable? Frame => Ctx.Scripting?.Navigable?.ChildFor(MNode);

    /// <summary>Implements <c>contentWindow</c>: the frame's window, null while the element is in no document that shows frames.</summary>
    public virtual partial Window? ContentWindow => Frame?.ActiveWindow;

    /// <summary>Implements <c>contentDocument</c>: the frame's document when it is of this document's origin, else null.</summary>
    public virtual partial Document? ContentDocument =>
        Frame is { } frame && OriginAccess.SameOrigin(Ctx.Scripting!, frame.ActiveContext) ? frame.ActiveContext.DocumentObject : null;

    /// <summary>Implements <c>getSVGDocument()</c>: the content document when it is SVG.</summary>
    public virtual partial Document? GetSVGDocument() => ContentDocument is { ContentType: "image/svg+xml" } svg ? svg : null;
}
