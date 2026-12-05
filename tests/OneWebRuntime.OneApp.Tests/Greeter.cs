using OneUI.Components;

namespace RecursiveAI.OneWebRuntime.OneApp.Tests;

/// <summary>A component offered to script as the custom element <c>x-greeter</c>.</summary>
public partial class Greeter
{
    [Param]
    public partial string Who { get; set; }

    public Greeter()
    {
        Who = "nobody";
    }
}
