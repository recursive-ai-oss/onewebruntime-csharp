using D3App.D3;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Svg;

namespace D3App;

/// <summary>
/// A bar chart drawn from C# with d3 through the typed proxies generated from d3's declarations: scales, a selection, a data join, attribute
/// callbacks and an event listener are C# calls and delegates, and the elements it makes are the same objects the web API gives C#.
/// </summary>
public sealed class CsharpChart
{
    private const double Width = 300;
    private const double Height = 120;

    private readonly ScaleBand<string> _x;
    private readonly ScaleContinuousNumeric<double, double> _y;
    private readonly Selection<Element, JsValue, JsValue, JsValue> _svg;

    private CsharpChart(Element container, Action<string> onBar)
    {
        _x = D3Exports.ScaleBand<string>();
        _x.Range([0.0, Width]);
        _x.Padding(0.2);
        ScaleLinear<double, double> y = D3Exports.ScaleLinear<double, double>();
        y.Range([Height, 0.0]);
        _y = y;
        _svg = D3Exports.Select<Element, JsValue>(container).Append<Element>("svg");
        _svg.Attr("id", "csharp-chart").Attr("width", Width).Attr("height", Height);
        OnBar = onBar;
    }

    /// <summary>Called with the month of a bar when it receives a <c>click</c>.</summary>
    public Action<string> OnBar { get; }

    /// <summary>The scale that places a month.</summary>
    public ScaleBand<string> X => _x;

    /// <summary>The scale that sizes a value.</summary>
    public ScaleContinuousNumeric<double, double> Y => _y;

    /// <summary>Draws a chart into <paramref name="container"/>.</summary>
    /// <param name="container">The element that receives the svg.</param>
    /// <param name="data">The rows.</param>
    /// <param name="onBar">Called with the month of a clicked bar.</param>
    public static CsharpChart Draw(Element container, IReadOnlyList<Datum> data, Action<string> onBar)
    {
        var chart = new CsharpChart(container, onBar);
        chart.Update(data);
        return chart;
    }

    /// <summary>Joins new rows to the bars by position: bars for rows past the old count enter, the others take the new values, bars past the new count leave. (A key function takes a union of the old and new datum, which a script cannot yet convert into a C# delegate argument.)</summary>
    /// <param name="data">The rows.</param>
    public void Update(IReadOnlyList<Datum> data)
    {
        _x.Domain(data.Select(d => d.Month).ToList());
        _y.Domain([0.0, data.Max(d => d.Value)]);
        _svg.SelectAll<Element, Datum>("rect")
            .Data<Datum>(data.ToList())
            .Join<string, Datum>("rect")
            .Attr("class", "c-bar")
            .Attr("x", (d, _, _) => _x.Invoke(d.Month) ?? 0)
            .Attr("width", _x.Bandwidth())
            .Attr("y", (d, _, _) => _y.Invoke(d.Value))
            .Attr("height", (d, _, _) => Height - _y.Invoke(d.Value))
            .On("click", (_, d) => OnBar(d.Month));
    }
}
