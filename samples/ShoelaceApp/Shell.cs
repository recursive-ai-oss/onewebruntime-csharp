using OneUI.Components;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Proxies;
using ShoelaceApp.Shoelace;
using ShoelaceApp.WebAwesome;

namespace ShoelaceApp;

/// <summary>
/// The window's component, written in OneUI markup: a form and the overlays around it made of Shoelace components (<c>sl-*</c>) and the same
/// again with Web Awesome (<c>wa-*</c>). Attributes are checked against the generated proxies, events arrive as C# handlers and <c>ref</c>
/// gives the typed proxy.
/// </summary>
public partial class Shell
{
    /// <summary>The line under the page.</summary>
    [State]
    public partial string Status { get; set; }

    /// <summary>Creates the window's component.</summary>
    public Shell()
    {
        Status = "ready";
    }

    // Markup writes an enum-typed attribute as an expression; these are the values it uses.
    /// <summary>Shoelace button type <c>submit</c>.</summary>
    public SlButtonType SlSubmit { get; } = SlButtonType.Submit;

    /// <summary>Shoelace button type <c>button</c>.</summary>
    public SlButtonType SlPlain { get; } = SlButtonType.Button;

    /// <summary>Shoelace button variant <c>primary</c>.</summary>
    public SlButtonVariant SlPrimary { get; } = SlButtonVariant.Primary;

    /// <summary>Shoelace alert variant <c>success</c>.</summary>
    public SlAlertVariant SlSuccess { get; } = SlAlertVariant.Success;

    /// <summary>Web Awesome button type <c>submit</c>.</summary>
    public WaButtonType WaSubmit { get; } = WaButtonType.Submit;

    /// <summary>Web Awesome variant <c>brand</c>.</summary>
    public WaStepVariant WaBrand { get; } = WaStepVariant.Brand;

    /// <summary>Web Awesome variant <c>success</c>.</summary>
    public WaStepVariant WaSuccess { get; } = WaStepVariant.Success;

    /// <summary>The Shoelace name field.</summary>
    public ElementRef<SlInput> Name { get; } = new();

    /// <summary>The Shoelace dialog.</summary>
    public ElementRef<SlDialog> Dialog { get; } = new();

    /// <summary>The Shoelace drawer.</summary>
    public ElementRef<SlDrawer> Drawer { get; } = new();

    /// <summary>The Shoelace tab group.</summary>
    public ElementRef<SlTabGroup> Tabs { get; } = new();

    /// <summary>What C# handlers saw, in order: one line per event.</summary>
    public List<string> Log { get; } = [];

    private void OpenDialog() => _ = Dialog.Proxy.Show();

    private void CloseDialog() => _ = Dialog.Proxy.Hide();

    private void OpenDrawer() => _ = Drawer.Proxy.Show();

    private void CloseDrawer() => _ = Drawer.Proxy.Hide();

    private void OnChange(CustomEvent e) => Log.Add("sl-change " + ((Element)e.Target!).Id);

    private void OnAfterShow(CustomEvent e) => Log.Add("sl-after-show " + ((Element)e.Target!).Id);

    private void OnAfterHide(CustomEvent e) => Log.Add("sl-after-hide " + ((Element)e.Target!).Id);

    private void OnTabShow(CustomEvent<SlTabShowEvent> e) => Log.Add("sl-tab-show");
}
