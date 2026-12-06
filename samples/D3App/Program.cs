using D3App;

// A OneApp window hosting a page that draws with d3 from npm.
//
//   D3App                              the window
//   D3App --headless                   no window system: draw the charts, drive the page and print what happened
//   D3App --headless --capture <dir>   the same, writing PNGs of the window at the steps the Chrome trace snapshots
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();

using var app = D3AppHost.Start(headless);
app.Mount();

if (headless || capture is not null)
{
    try
    {
        Tour.RunAsync(app.Driver, Console.WriteLine, capture).GetAwaiter().GetResult();
    }
    catch (Exception e)
    {
        Console.Error.WriteLine("tour failed: " + e);
        return 1;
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
