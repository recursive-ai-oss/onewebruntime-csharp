using VueApp;

// A OneApp window hosting a Vue application from npm.
//
//   VueApp                          the window
//   VueApp --headless --tour        no window system: mount Vue, drive the page and print what happened
//   VueApp --headless --capture <dir>   the same, writing PNGs of the window at the steps the Chrome trace snapshots
//   --production                      Vue's production build instead of the development build
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();

using var app = VueAppHost.Start(headless, args.Contains("--production"));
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
