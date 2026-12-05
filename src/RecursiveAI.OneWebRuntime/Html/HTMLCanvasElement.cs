namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The <c>canvas</c> element's size (HTML §4.12.5): <c>width</c> and <c>height</c> reflect the content attributes with the defaults 300 and
/// 150. There is no drawing context in this build, so <c>getContext</c> is absent and a page that tests for it takes its no-canvas path.
/// </summary>
public partial class HTMLCanvasElement
{
    /// <summary>Implements <c>width</c>: the <c>width</c> attribute as a non-negative integer, 300 when it is missing or invalid.</summary>
    protected virtual partial uint WidthCore
    {
        get => (uint)Reflect.GetInteger(this, "width", 300, 0, int.MaxValue, Limit.Unsigned);
        set => Reflect.SetInteger(this, "width", value, 300, 0, int.MaxValue, Limit.Unsigned);
    }

    /// <summary>Implements <c>height</c>: the <c>height</c> attribute as a non-negative integer, 150 when it is missing or invalid.</summary>
    protected virtual partial uint HeightCore
    {
        get => (uint)Reflect.GetInteger(this, "height", 150, 0, int.MaxValue, Limit.Unsigned);
        set => Reflect.SetInteger(this, "height", value, 150, 0, int.MaxValue, Limit.Unsigned);
    }
}
