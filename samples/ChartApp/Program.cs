using ChartApp;

// A OneApp window hosting a Chart.js application from npm.
//
//   ChartApp                          the window
//   ChartApp --headless --tour        no window system: mount the charts, drive the page and print what happened
//   ChartApp --headless --geometry    print where the charts, legends and points are (where a trace points)
//   ChartApp --headless --capture <dir>   the same, writing PNGs of the window at the steps the Chrome trace takes pixel snapshots at
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();

using var app = ChartAppHost.Start(headless);
app.Mount();

if (args.Contains("--geometry"))
{
    Console.WriteLine(app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate("JSON.stringify(window.__geometry())")));
    return 0;
}

if (headless || capture is not null)
{
    try
    {
        Tour.RunAsync(app.Driver, Console.WriteLine, capture).GetAwaiter().GetResult();
    }
    finally
    {
        foreach (string entry in app.Log)
        {
            Console.Error.WriteLine("page: " + entry);
        }
    }
    return 0;
}

app.Host.Run();
return 0;
