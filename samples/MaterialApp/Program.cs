using MaterialApp;

// A OneApp window with Material Web components from npm.
//
//   MaterialApp                          the window
//   MaterialApp --headless --tour        no window system: mount the page, drive it with the window's input and print what happened
//   --probe <js>                         with --tour: also print this expression after every step
//   MaterialApp --headless --capture <dir>   the same, writing PNGs of the window at the steps the Chrome trace snapshots
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();
string? probe = args.SkipWhile(a => a != "--probe").Skip(1).FirstOrDefault();

using var app = MaterialAppHost.Start(headless);
app.Mount();

if (headless || capture is not null)
{
    try
    {
        Tour.RunAsync(app.Driver, Console.WriteLine, capture, probe).GetAwaiter().GetResult();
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
