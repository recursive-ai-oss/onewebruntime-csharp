using RouterApp;

// A OneApp window hosting a React application with react-router from npm.
//
//   RouterApp                          the window
//   RouterApp --headless --tour        no window system: mount the router, drive the page and print what happened
//   RouterApp --headless --capture <dir>   the same, writing PNGs of the window at mounted, saved the user, searched and back to the long page
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();

using var app = RouterAppHost.Start(headless);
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
