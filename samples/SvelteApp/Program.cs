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

if (headless || capture is not null)
{
    try
    {
        Tour.RunAsync(app.Driver, Console.WriteLine, capture).GetAwaiter().GetResult();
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
