
namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Document
{
    // HTML §3.1.5 "Obsolete features" (Document.bgColor and siblings): each reflects a content attribute of the body element, and does
    // nothing when the document has none. A frameset is not a body element here.
    private string BodyAttribute(string name) => HtmlChild("body", frameset: false) is { IsNull: false } b ? b.GetAttribute(name) ?? string.Empty : string.Empty;

    private void SetBodyAttribute(string name, string value)
    {
        if (Ctx.Wrap(HtmlChild("body", frameset: false)) is Element body)
        {
            body.SetAttribute(name, value);
        }
    }

    /// <summary>Implements <c>fgColor</c>: the body's <c>text</c> attribute.</summary>
    protected virtual partial string FgColorCore { get => BodyAttribute("text"); set => SetBodyAttribute("text", value); }

    /// <summary>Implements <c>linkColor</c>: the body's <c>link</c> attribute.</summary>
    protected virtual partial string LinkColorCore { get => BodyAttribute("link"); set => SetBodyAttribute("link", value); }

    /// <summary>Implements <c>vlinkColor</c>: the body's <c>vlink</c> attribute.</summary>
    protected virtual partial string VlinkColorCore { get => BodyAttribute("vlink"); set => SetBodyAttribute("vlink", value); }

    /// <summary>Implements <c>alinkColor</c>: the body's <c>alink</c> attribute.</summary>
    protected virtual partial string AlinkColorCore { get => BodyAttribute("alink"); set => SetBodyAttribute("alink", value); }

    /// <summary>Implements <c>bgColor</c>: the body's <c>bgcolor</c> attribute.</summary>
    protected virtual partial string BgColorCore { get => BodyAttribute("bgcolor"); set => SetBodyAttribute("bgcolor", value); }
}
