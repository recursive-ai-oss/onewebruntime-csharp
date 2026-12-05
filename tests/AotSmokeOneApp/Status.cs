using OneUI.Components;

namespace RecursiveAI.OneWebRuntime.AotSmokeOneApp;

/// <summary>The only component: text from state.</summary>
public partial class Status
{
    [State]
    public partial string Text { get; set; }

    public Status()
    {
        Text = "no script here";
    }
}
