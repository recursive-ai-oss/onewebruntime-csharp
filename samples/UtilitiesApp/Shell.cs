using OneUI.Components;

namespace UtilitiesApp;

/// <summary>
/// The window's component, written in OneUI markup: the mount point of the form and a status line C# keeps up to date.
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
