using OneUI.Components;

namespace RecursiveAI.OneWebRuntime.OneApp.Tests;

/// <summary>A component of a C#-only window: no custom element, no script.</summary>
public partial class Plain
{
    [State]
    public partial string Text { get; set; }

    public Plain()
    {
        Text = "plain";
    }
}
