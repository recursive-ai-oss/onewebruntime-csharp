using ReactApp;

// A OneApp window hosting a React application from npm.
//
//   ReactApp                          the window
//   ReactApp --headless --tour        no window system: mount React, drive the page and print what happened
//   ReactApp --headless --capture <dir>   the same, writing PNGs of the window at mounted, filled the form, portal shown and the end
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();

using var app = ReactAppHost.Start(headless);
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
