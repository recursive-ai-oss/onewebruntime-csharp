namespace RecursiveAI.OneWebRuntime.Dom;

public partial class EventTarget
{
    /// <summary>
    /// Implements <c>addEventListener</c> (DOM §2.7): the page registers a function that calls <paramref name="callback"/>. The same listener object
    /// added twice with the same type and capture is one registration, as in the page, because both adds hand the page the same function.
    /// </summary>
    public virtual partial void AddEventListener(string type, EventListener? callback, Union<AddEventListenerOptions, bool>? options)
    {
        if (callback is not null)
        {
            Js.InvokeVoid(this, "addEventListener", [type, Callbacks.ForListener(callback), Js.Arg(options)]);
        }
    }

    /// <summary>Implements <c>removeEventListener</c> (DOM §2.7).</summary>
    public virtual partial void RemoveEventListener(string type, EventListener? callback, Union<EventListenerOptions, bool>? options)
    {
        if (callback is not null)
        {
            Js.InvokeVoid(this, "removeEventListener", [type, Callbacks.ForListener(callback), Js.Arg(options)]);
        }
    }
}
