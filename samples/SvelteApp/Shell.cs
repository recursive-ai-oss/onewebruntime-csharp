using OneUI.Components;
using RecursiveAI.OneWebRuntime.Proxies;
using SvelteApp.SvelteComponents;

namespace SvelteApp;

/// <summary>
/// The window's component, written in OneUI markup: two elements the Svelte application and C# render into, a Svelte custom element (compiled from
/// a <c>.svelte</c> file during the build) used like any other element through its generated typed proxy, and a status line C# keeps up to date.
/// </summary>
public partial class Shell
{
    /// <summary>The line under the page.</summary>
    [State]
    public partial string Status { get; set; }

    /// <summary>The Svelte custom element, as a typed proxy once the window is mounted.</summary>
    public ElementRef<CounterElement> Counter { get; } = new();

    /// <summary>What C# handlers saw, in order: one line per event.</summary>
    public List<string> Log { get; } = [];

    /// <summary>Creates the window's component.</summary>
    public Shell()
    {
        Status = "starting";
    }

    private void OnCountChange(CustomEvent<double> e)
    {
        Log.Add("count-change " + e.Detail);
        Status = "count: " + e.Detail;
    }
}
