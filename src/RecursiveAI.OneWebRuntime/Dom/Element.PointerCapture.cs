namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Element
{
    /// <summary>Implements <c>setPointerCapture(pointerId)</c> (Pointer Events §9.1): the element becomes the pending capture target of the pointer; <c>gotpointercapture</c> fires before the pointer's next event.</summary>
    /// <exception cref="WebDomException"><c>NotFoundError</c> for a pointer that does not exist; <c>InvalidStateError</c> when the element is not connected.</exception>
    public virtual partial void SetPointerCapture(int pointerId) => Ctx.Captures.Set(pointerId, MNode);

    /// <summary>Implements <c>releasePointerCapture(pointerId)</c>: releases the capture when this element is its target.</summary>
    /// <exception cref="WebDomException"><c>NotFoundError</c> for a pointer that does not exist.</exception>
    public virtual partial void ReleasePointerCapture(int pointerId) => Ctx.Captures.Release(pointerId, MNode);

    /// <summary>Implements <c>hasPointerCapture(pointerId)</c>.</summary>
    public virtual partial bool HasPointerCapture(int pointerId) => Ctx.Captures.Has(pointerId, MNode);
}
