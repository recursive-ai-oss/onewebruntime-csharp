using ReactApp;

// A OneApp window hosting a React application from npm.
//
//   ReactApp                          the window
//   ReactApp --headless --tour        no window system: mount React, drive the page and print what happened
//   ReactApp --headless --capture <dir>   the same, writing PNGs of the window before and after the tour
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();

using var app = ReactAppHost.Start(headless);
app.Mount();

if (headless || capture is not null)
{
    if (capture is not null)
    {
        Directory.CreateDirectory(capture);
        app.Capture().SavePng(Path.Combine(capture, "1-mounted.png"));
    }
    try
    {
        Tour.Run(app, Console.WriteLine);
    }
    finally
    {
        foreach (string entry in app.Log)
        {
            Console.Error.WriteLine("page: " + entry);
        }
    }
    if (capture is not null)
    {
        app.Capture().SavePng(Path.Combine(capture, "2-after-tour.png"));
    }
    return 0;
}

app.Host.Run();
return 0;
