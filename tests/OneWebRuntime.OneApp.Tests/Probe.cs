using OneUI.Components;

namespace RecursiveAI.OneWebRuntime.OneApp.Tests;

/// <summary>A window's component that uses script elements: an untyped one, and two typed through proxies.</summary>
public partial class Probe
{
    [State]
    public partial string Label { get; set; }

    [State]
    public partial double Level { get; set; }

    [State]
    public partial bool Muted { get; set; }

    [State]
    public partial bool ShowRow { get; set; }

    public Probe()
    {
        Label = "first";
        ShowRow = true;
    }

    public ElementRef<PlayerElement> Player { get; } = new();

    public ElementRef<RowElement> Row { get; } = new();

    public int Pings { get; private set; }

    public int OuterPings { get; private set; }

    public int Clicks { get; private set; }

    private void OnPing(DomEvent e) => Pings++;

    private void OnOuterPing(DomEvent e) => OuterPings++;

    private void OnClick(MouseEvent e) => Clicks++;
}
