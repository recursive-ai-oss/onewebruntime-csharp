using SolidApp;

// A OneApp window hosting a Solid application from npm.
//
//   SolidApp                          the window
//   SolidApp --headless --tour        no window system: mount Solid, drive the page and print what happened
//   SolidApp --headless --capture <dir>   the same, writing PNGs of the window at mounted, filled the form, portal shown and the end
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();

using var app = SolidAppHost.Start(headless);
app.Mount();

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
