using OneUI.Components;

namespace RecursiveAI.OneWebRuntime.AotSmokeOneApp;

/// <summary>The window's only component: text from state.</summary>
public partial class Window
{
    [State]
    public partial string Text { get; set; }

    public Window()
    {
        Text = "no script here";
    }
}
