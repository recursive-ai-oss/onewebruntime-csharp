using MaterialApp.Material;
using OneUI.Components;
using RecursiveAI.OneWebRuntime.Dom;

namespace MaterialApp;

/// <summary>
/// The window's component, written in OneUI markup: Material Web components from npm are used like any other element through the typed
/// proxies generated from the package's declarations and custom elements manifest, and <c>ref</c> gives the typed proxy.
/// </summary>
public partial class Shell
{
    /// <summary>The line under the page: follows the form and the dialog.</summary>
    [State]
    public partial string Status { get; set; }

    /// <summary>Creates the window's component with its first state.</summary>
    public Shell()
    {
        Status = "ready";
    }

    /// <summary>The Save button.</summary>
    public ElementRef<MdFilledButton> Save { get; } = new();

    /// <summary>The name field.</summary>
    public ElementRef<MdOutlinedTextField> Name { get; } = new();

    /// <summary>The email field.</summary>
    public ElementRef<MdFilledTextField> Email { get; } = new();

    /// <summary>The colour select.</summary>
    public ElementRef<MdOutlinedSelect> Colour { get; } = new();

    /// <summary>The agreement checkbox.</summary>
    public ElementRef<MdCheckbox> Agree { get; } = new();

    /// <summary>The notification switch.</summary>
    public ElementRef<MdSwitch> Notify { get; } = new();

    /// <summary>The volume slider.</summary>
    public ElementRef<MdSlider> Volume { get; } = new();

    /// <summary>The tab bar.</summary>
    public ElementRef<MdTabs> Tabs { get; } = new();

    /// <summary>The menu.</summary>
    public ElementRef<MdMenu> Menu { get; } = new();

    /// <summary>The button that opens the dialog.</summary>
    public ElementRef<MdFilledTonalButton> OpenDialog { get; } = new();

    /// <summary>The dialog.</summary>
    public ElementRef<MdDialog> Dialog { get; } = new();

    /// <summary>What C# handlers saw, in order: one line per event.</summary>
    public List<string> Log { get; } = [];

    private void OnSave(MouseEvent e) => Log.Add("save clicked");

    private void OnMenuButton(MouseEvent e)
    {
        Menu.Proxy!.Open = !Menu.Proxy.Open;
        Log.Add("menu " + (Menu.Proxy.Open ? "opened" : "closed"));
    }

    private void OnOpenDialog(MouseEvent e) => _ = Dialog.Proxy!.Show();

    private void OnSubmit(DomEvent e)
    {
                Log.Add("submit");
        Status = "submitted";
    }

    /// <summary>Called for the dialog's <c>closed</c> event, which the component dispatches itself after its closing animation.</summary>
    public void OnDialogClosed(Event e)
    {
        Log.Add("dialog closed " + Dialog.Proxy!.ReturnValue);
        Status = "dialog closed";
    }

    private void OnDialogCancel(MouseEvent e) => _ = Dialog.Proxy!.Close("cancel");

    private void OnDialogOk(MouseEvent e) => _ = Dialog.Proxy!.Close("ok");

    /// <summary>The small floating action button size.</summary>
    public static FabSize SmallFab => FabSize.Small;
}
