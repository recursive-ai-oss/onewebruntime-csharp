using ChartApp.ChartJs;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Html;

namespace ChartApp;

/// <summary>
/// A chart made from C#: the configuration is typed (<see cref="ChartConfiguration{TType, TData, TLabel}"/> and its records come from Chart.js's own
/// declarations), the chart is Chart.js's own <c>Chart</c> object, and <c>onClick</c> is a C# delegate.
/// </summary>
public sealed class CSharpChart : IDisposable
{
    private readonly IAppDriver _app;
    private readonly HTMLCanvasElement _canvas;

    /// <summary>The numbers of the first dataset a click on a bar can name, in click order.</summary>
    public List<string> Clicks { get; } = [];

    /// <summary>Chart.js's chart.</summary>
    public Chart<string, IReadOnlyList<double>, string> Chart { get; }

    /// <summary>Makes a bar chart in the page's <c>#csharp-box</c> and waits for its first animation to finish.</summary>
    /// <param name="app">A mounted app.</param>
    private CSharpChart(IAppDriver app)
    {
        _app = app;
        var document = app.Document;
        _canvas = (HTMLCanvasElement)document.CreateElement("canvas");
        document.GetElementById("csharp-box")!.AppendChild(_canvas);
        var config = new ChartConfiguration<string, IReadOnlyList<double>, string>
        {
            Type = "bar",
            Data = new ChartData<string, IReadOnlyList<double>, string>
            {
                Labels = ["Mon", "Tue", "Wed"],
                Datasets =
                [
                    new ChartDatasetOptions<IReadOnlyList<double>, string> { Label = "From C#", Data = [3, 1, 2], BackgroundColor = "#16a34a" },
                ],
            },
            Options = new ChartOptions<string>
            {
                Responsive = true,
                MaintainAspectRatio = false,
                OnClick = (_, elements, chart) => Clicks.Add(string.Join(",", elements.Select(e => e.DatasetIndex + ":" + e.Index)) + " of " + chart.Data.Labels!.Count),
            },
        };
        Chart = new Chart<string, IReadOnlyList<double>, string>(_canvas, config);
    }

    /// <summary>Makes the chart and waits for its first animation to finish.</summary>
    /// <param name="app">A mounted app.</param>
    public static async Task<CSharpChart> CreateAsync(IAppDriver app)
    {
        var chart = new CSharpChart(app);
        await app.WaitIdleAsync().ConfigureAwait(true);
        return chart;
    }

    /// <summary>Where the centre of a bar is, in window coordinates.</summary>
    /// <param name="index">The bar's index.</param>
    public (double X, double Y) BarCentre(int index)
    {
        var rect = _canvas.GetBoundingClientRect();
        ChartArea area = Chart.ChartArea;
        double step = (area.Right - area.Left) / Chart.Data.Labels!.Count;
        double value = Chart.Data.Datasets[0].Data[index];
        double max = Chart.Scales["y"].Max;
        double top = area.Bottom - ((area.Bottom - area.Top) * value / max);
        return (rect.Left + area.Left + (step * (index + 0.5)), rect.Top + ((top + area.Bottom) / 2));
    }

    /// <summary>The colour of a pixel of the chart's canvas, as <c>#rrggbb</c>.</summary>
    /// <param name="x">Canvas pixel column.</param>
    /// <param name="y">Canvas pixel row.</param>
    public string Pixel(int x, int y)
    {
        var data = _canvas.GetContext("2d")!.Value.As1().GetImageData(x, y, 1, 1).Data.As1().Span;
        return "#" + data[0].ToString("x2") + data[1].ToString("x2") + data[2].ToString("x2");
    }

    /// <summary>Destroys the chart (Chart.js removes its listeners and its resize observer) and removes the canvas. It does not wait for the page, so a caller that needs a settled page awaits <see cref="IAppDriver.SettleAsync"/> itself.</summary>
    public void Dispose()
    {
        Chart.Destroy();
        _canvas.Remove();
    }
}
