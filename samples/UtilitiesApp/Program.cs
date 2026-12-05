using UtilitiesApp;

// A OneApp window hosting a booking form that uses date-fns and Zod from npm.
//
//   UtilitiesApp                       the window
//   UtilitiesApp --headless --tour     no window system: fill the form with the window's input and print the page's facts after every step
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();

using var app = UtilitiesAppHost.Start(headless);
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
