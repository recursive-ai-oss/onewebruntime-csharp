using SvelteApp;

// A OneApp window hosting a Svelte application from npm.
//
//   SvelteApp                          the window
//   SvelteApp --headless --tour        no window system: mount Svelte, drive the page and print what happened
//   SvelteApp --headless --capture <dir>   the same, writing PNGs of the window before and after the tour
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();

using var app = SvelteAppHost.Start(headless);
app.Mount();
// DEBUG-BEGIN
string? evalJs = Environment.GetEnvironmentVariable("OWR_EVAL");
if (evalJs is not null)
{
    app.Web.RunScript("window.addEventListener('error', e => console.error('window error: ' + e.message)); window.addEventListener('unhandledrejection', e => console.error('unhandled rejection: ' + e.reason));");
    foreach (string js in evalJs.Split("|||"))
    {
        if (js.StartsWith("click:", StringComparison.Ordinal)) { app.Click(app.Web.Document.QuerySelector(js[6..])!); continue; }
        try { Console.WriteLine("> " + js + " => " + app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate(js))); } catch (Exception e) { Console.WriteLine("! " + e.Message); }
        app.Settle();
    }
    foreach (string entry in app.Log) Console.WriteLine("page: " + entry);
    return 0;
}
// DEBUG-END

if (headless || capture is not null)
{
    try
    {
        Tour.Run(app, Console.WriteLine, capture);
    }
    catch (Exception e)
    {
        Console.Error.WriteLine("tour failed: " + e.Message);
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
