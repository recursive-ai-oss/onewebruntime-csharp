using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Element
{
    /// <summary>Implements <c>setPointerCapture(pointerId)</c> (Pointer Events §10.1): the element becomes the pending capture target of the pointer; <c>gotpointercapture</c> fires before the pointer's next event. A pointer with no button down takes no capture, and that is not an error.</summary>
    /// <exception cref="DomException"><c>NotFoundError</c> for a pointer that does not exist; <c>InvalidStateError</c> when the element is not connected.</exception>
    public virtual partial void SetPointerCapture(int pointerId) =>
        Check(pointerId, Ctx.InputLayout?.SetPointerCapture(pointerId, MNode) ?? NoRenderer(pointerId));

    /// <summary>Implements <c>releasePointerCapture(pointerId)</c> (Pointer Events §10.2): releases the capture when this element is its target; <c>lostpointercapture</c> fires before the pointer's next event.</summary>
    /// <exception cref="DomException"><c>NotFoundError</c> for a pointer that does not exist.</exception>
    public virtual partial void ReleasePointerCapture(int pointerId) =>
        Check(pointerId, Ctx.InputLayout?.ReleasePointerCapture(pointerId, MNode) ?? NoRenderer(pointerId));

    /// <summary>Implements <c>hasPointerCapture(pointerId)</c> (Pointer Events §10.3): true from <c>setPointerCapture</c> on, before <c>gotpointercapture</c> fires.</summary>
    public virtual partial bool HasPointerCapture(int pointerId) => Ctx.InputLayout?.HasPointerCapture(pointerId, MNode) ?? false;

    // Without a renderer no input arrives; the mouse (id 1) still exists, so asking about it is not an error.
    private static PointerCaptureOutcome NoRenderer(int pointerId) => pointerId == 1 ? PointerCaptureOutcome.NoEffect : PointerCaptureOutcome.InvalidPointerId;

    private static void Check(int pointerId, PointerCaptureOutcome outcome)
    {
        _ = pointerId;
        switch (outcome)
        {
            case PointerCaptureOutcome.InvalidPointerId:
                throw new DomException("No active pointer with the given id is found.", "NotFoundError");
            case PointerCaptureOutcome.NotConnected:
                throw new DomException("The element is not connected.", "InvalidStateError");
        }
    }
}
