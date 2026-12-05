using JsComponents.OwrCards;
using OneUI.Components;
using RecursiveAI.OneWebRuntime.Proxies;

namespace JsComponents;

/// <summary>
/// The window's component, written in OneUI markup: a Lit counter card and a vanilla tab container from npm are used like any other element,
/// through the typed proxies generated from their declarations. Their properties are bound to state, their events are handled here in C#,
/// and <c>ref</c> gives the typed proxy.
/// </summary>
public partial class Shell
{
    /// <summary>What the text field holds: two-way bound in the markup.</summary>
    [State]
    public partial string Typed { get; set; }

    /// <summary>The card's heading: bound to the card's <c>heading</c> property; the text field's text once there is some.</summary>
    public string Heading => Typed.Length > 0 ? Typed : "Clicks";

    /// <summary>The card's colour theme: an enum the proxy maps to the script's string values.</summary>
    [State]
    public partial CounterTheme Theme { get; set; }

    /// <summary>The line under the stage: follows the elements' events.</summary>
    [State]
    public partial string Status { get; set; }

    /// <summary>Creates the window's component with its first state.</summary>
    public Shell()
    {
        Typed = "";
        Status = "starting";
    }

    /// <summary>The Lit card, as a typed proxy once the window is mounted.</summary>
    public ElementRef<OwrCounterCard> Card { get; } = new();

    /// <summary>The vanilla tab container, as a typed proxy once the window is mounted.</summary>
    public ElementRef<TabContainer.TabContainerElement> Tabs { get; } = new();

    /// <summary>What C# handlers saw, in order: one line per event.</summary>
    public List<string> Log { get; } = [];

    private void OnCountChange(CustomEvent<CountChange> e)
    {
        Log.Add("count-change " + e.Detail.Previous + "->" + e.Detail.Current);
        Status = "count: " + e.Detail.Current;
    }

    private void OnTabChanged(TabContainer.TabContainerChangeEvent e)
    {
        Log.Add("tab-container-changed " + e.TabIndex);
        Status = "tab: " + e.TabIndex;
    }

    private void OnTabChange(TabContainer.TabContainerChangeEvent e) => Log.Add("tab-container-change " + e.TabIndex);
}
