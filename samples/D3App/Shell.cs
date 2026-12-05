using OneUI.Components;

namespace D3App;

/// <summary>
/// The window's component, written in OneUI markup: a heading, two elements the page's d3 code draws into, one C# draws into, and a status line C#
/// keeps up to date.
/// </summary>
public partial class Shell
{
    /// <summary>The line under the page.</summary>
    [State]
    public partial string Status { get; set; }

    /// <summary>Creates the window's component.</summary>
    public Shell()
    {
        Status = "starting";
    }
}
