namespace RecursiveAI.OneWebRuntime.Html;

public partial class HTMLIFrameElement
{
    /// <summary>Implements <c>srcdoc</c> (HTML §4.8.5): the content attribute, empty when absent. Rendering the document it names needs child browsing contexts.</summary>
    protected virtual partial string SrcdocCore
    {
        get => Reflect.GetString(this, "srcdoc");
        set => Reflect.SetString(this, "srcdoc", value);
    }
}
