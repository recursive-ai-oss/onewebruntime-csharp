using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

public partial class Window
{
    /// <summary>Implements <c>getSelection()</c> (Selection API §4.2): the selection of the window's document.</summary>
    public virtual partial Selection? GetSelection() => Document.GetSelection();
}
