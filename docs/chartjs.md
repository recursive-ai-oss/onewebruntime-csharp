# Chart.js in a OneApp window

`samples/ChartApp` runs Chart.js 4 from npm in a OneApp window: four charts on canvases, driven by the window's own input, and a chart that C# makes through the typed proxies generated from Chart.js's own declarations. It follows the other framework samples (`docs/react.md`): packages resolved by the npm step with integrity checks, an import map, proxies generated from the package's declarations.

## The pieces

- **`samples/ChartApp.Elements`**: a library with `<JsPackage Include="chart.js">` (and its one dependency, `@kurkle/color`), the page's own module under `js/app/` and the generated proxies. `onewebruntime.lock.json` holds the resolved versions and integrity values.
- **`samples/ChartApp`**: the window. `Shell.html` has a box for each chart and one for the chart C# makes (`#csharp-box`). `Tour.cs` is the scripted walk; `CSharpChart.cs` is the chart made from C#.
- **`js/app/charts.js`**: a line chart (two series, an index tooltip, a plugin of the page's own that counts updates and paints a marker), a bar chart (per-bar colours), a doughnut and a scatter chart; all responsive with `maintainAspectRatio: false` in a fixed-size box, animations of 200 ms, a timer that updates data (`startTicker`), and a function that changes a container's width (`setWidth`). `facts.js` reads the state a trace compares: each chart's size, chart area, scale limits, visible datasets, active elements, tooltip text, the colour of the pixel at the first three data points, and the plugin's marker.

## From C#

```csharp
var config = new ChartConfiguration<string, IReadOnlyList<double>, string>
{
    Type = "bar",
    Data = new ChartData<string, IReadOnlyList<double>, string>
    {
        Labels = ["Mon", "Tue", "Wed"],
        Datasets = [new ChartDatasetOptions<IReadOnlyList<double>, string> { Label = "From C#", Data = [3, 1, 2], BackgroundColor = "#16a34a" }],
    },
    Options = new ChartOptions<string>
    {
        Responsive = true,
        OnClick = (_, elements, chart) => clicks.Add(elements.Count),     // a C# delegate; the elements are typed
    },
};
var chart = new Chart<string, IReadOnlyList<double>, string>(canvas, config);
chart.Data.Datasets[0].Data = [5, 6, 7];      // the live dataset: no copy
chart.Update();
double max = chart.Scales["y"].Max;
chart.Destroy();
```

Chart.js's declarations compute the options and dataset types from the chart type (`ChartTypeRegistry[TType]`); the generator maps them to one record with the members of every chart type (`docs/proxies.md`, "Types computed from a type parameter"), so the type argument is `string` and a wrong member for the chosen `Type` is not a compile error. A chart the page made is reached through the app module's declarations (`AppModule.SeriesChart("bar")`). `Chart.Id` is declared `string` but is a number at run time, so reading it throws; the declarations are Chart.js's own.

## Running it

```
ChartApp                                  the window
ChartApp --headless --tour                no window system: mount, drive the charts with the window's input, print the page's facts after every step
ChartApp --headless --capture <dir>       the same, with PNGs at mounted, hover line and resized
ChartApp --headless --geometry            where each canvas, legend item and data point is (where a trace points)
```

A window does not draw canvas bitmaps itself yet, so a capture is composited by `OneAppWebRuntime.PaintCanvases` (`docs/canvas.md`).

## What Chart.js needed from the platform

Found by running it, each with a test: canvas scripts in a OneApp window (`OneAppWebRuntimeOptions.Canvas`); `MouseEvent.offsetX/Y` read after dispatch (Chart.js handles events on the next animation frame; see `docs/input-events.md`); and in the proxy runtime, lists of generated classes, dictionaries and the conversions of a delegate's parameters.

## Comparison with Chrome

`testdata/oracle/chartjs/run-compare.sh <work>` runs `trace.json` on Chrome for Testing and on the sample window, compares the facts of every step (`compare-facts.py`) and diffs captures at three steps; it also runs `testdata/oracle/mouse-offset`, which settles what an event reports for `offsetX` after dispatch. Times are not compared: the page's `__idle()` waits for a quiet quarter of a second.
