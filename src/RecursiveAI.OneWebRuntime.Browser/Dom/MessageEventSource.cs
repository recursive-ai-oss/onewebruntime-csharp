using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

public partial class MessageEvent
{
    /// <summary><c>source</c>: the window or port that sent the message.</summary>
    public virtual partial Union<Window, MessagePort>? Source => Js.ToUnion<Window, MessagePort>(Js.Get(this, "source"));
}
