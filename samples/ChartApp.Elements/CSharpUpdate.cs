using ChartApp.ChartJs;
using RecursiveAI.OneWebRuntime.Corpus;

namespace ChartApp;

/// <summary>What the tour does from C# to a chart the page's script made: it reaches the same <c>Chart</c> object through the generated proxy.</summary>
internal static class CSharpUpdate
{
    /// <summary>Adds a bar to the bar chart and updates it.</summary>
    /// <param name="app">A mounted app.</param>
    public static void Run(IAppDriver app)
    {
        var bar = AppModule.SeriesChart("bar") ?? throw new InvalidOperationException("The page has no bar chart.");
        ChartData<string, IReadOnlyList<double>, string> data = bar.Data;
        data.Labels = [.. data.Labels!, "Purple"];
        data.Datasets[0].Data = [.. data.Datasets[0].Data, 8];
        bar.Data = data;
        bar.Update();
    }
}
