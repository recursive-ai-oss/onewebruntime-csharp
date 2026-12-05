using OneUI.Components;

namespace RouterApp;

/// <summary>
/// The window's component, written in OneUI markup: three elements React and C# render into, and a status line C# keeps up to date.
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
