using ShoelaceApp;

// A OneApp window with Shoelace and Web Awesome components from npm.
//
//   ShoelaceApp                      the window
//   ShoelaceApp --headless --tour    no window system: mount the page, drive it with the window's input and print the facts after each step
//   ShoelaceApp --headless --capture <dir>   the same, writing PNGs at the steps the Chrome trace snapshots
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();

using var app = ShoelaceAppHost.Start(headless);
app.Mount();

if (headless || capture is not null)
{
    try
    {
        Tour.RunAsync(app.Driver, capture, Console.WriteLine).GetAwaiter().GetResult();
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
