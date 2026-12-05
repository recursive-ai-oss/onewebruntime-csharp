namespace RecursiveAI.OneWebRuntime.Html;

public partial class HTMLBaseElement
{
    /// <summary>
    /// Implements <c>href</c> (HTML §4.2.3): the <c>href</c> content attribute parsed against the document's fallback base URL (its URL, not the
    /// base the element itself defines); the attribute value as written when that fails; the empty string when absent.
    /// </summary>
    protected virtual partial string HrefCore
    {
        get => GetAttribute("href") is { } v ? UrlResolution.Resolve(v, NodeDocument.URL) ?? v : string.Empty;
        set => SetAttribute("href", value);
    }
}

public partial class HTMLIFrameElement
{
    /// <summary>Implements <c>srcdoc</c> (HTML §4.8.5): the content attribute, empty when absent. Rendering the document it names needs child browsing contexts.</summary>
    protected virtual partial string SrcdocCore
    {
        get => Reflect.GetString(this, "srcdoc");
        set => Reflect.SetString(this, "srcdoc", value);
    }
}
