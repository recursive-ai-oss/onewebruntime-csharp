using JsComponents;

// A OneApp window with a Lit component and a vanilla custom element from npm.
//
//   JsComponents                     the window
//   JsComponents --headless --tour   no window system: mount the elements, drive them from C#, print what happened
//   JsComponents --headless --capture <dir>   the same, writing PNGs of the window before and after the tour
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();

using var app = JsComponentsApp.Start(headless);
app.Mount();

if (headless || capture is not null)
{
    if (capture is not null)
    {
        Directory.CreateDirectory(capture);
        app.Capture().SavePng(Path.Combine(capture, "1-mounted.png"));
    }
    foreach (string line in Tour.Run(app))
    {
        Console.WriteLine(line);
    }
    if (capture is not null)
    {
        app.Capture().SavePng(Path.Combine(capture, "2-after-tour.png"));
    }
    return 0;
}

app.Host.Run();
return 0;
