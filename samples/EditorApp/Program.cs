using EditorApp;

// A OneApp window hosting a CodeMirror 6 editor from npm.
//
//   EditorApp                          the window
//   EditorApp --headless --tour        no window system: mount the editors, drive the page and print what happened
//   EditorApp --headless --eval <js> [--click x,y] [--keys chords] [--type text] [--then <js>]   a script, a click, typing, then a second script (finds out what a page does)
//   EditorApp --headless --geometry    print where the editors are (where a trace points)
//   EditorApp --headless --capture <dir>   the same, writing PNGs of the window at the steps the Chrome trace takes pixel snapshots at
bool headless = args.Contains("--headless");
string? capture = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();

using var app = EditorAppHost.Start(headless);
app.Mount();

if (args.Contains("--geometry"))
{
    Console.WriteLine(app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate("JSON.stringify(window.__geometry())")));
    return 0;
}

if (args.SkipWhile(a => a != "--eval").Skip(1).FirstOrDefault() is { } script)
{
    // Runs a script after mounting, waits for the page to go quiet and prints what the second script (--then) returns, or the first one's result.
    string Run(string code) => app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate(code));
    Console.WriteLine(Run(script));
    app.WaitIdle();
    if (args.SkipWhile(a => a != "--click").Skip(1).FirstOrDefault() is { } point)
    {
        string[] xy = point.Split(',');
        app.ClickAt(double.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture));
        app.WaitIdle();
    }
    if (args.SkipWhile(a => a != "--keys").Skip(1).FirstOrDefault() is { } keys)
    {
        // Comma-separated chords such as ctrl+f, Enter, Escape, shift+ArrowLeft, run one after the other.
        foreach (string chord in keys.Split(','))
        {
            if (chord.StartsWith("type:", StringComparison.Ordinal))
            {
                app.Type(chord[5..]);
                app.WaitIdle();
                continue;
            }

            string[] parts = chord.Split('+');
            OnePlatform.Key[] modifiers = [.. parts[..^1].Select(m => m.ToLowerInvariant() switch { "ctrl" => OnePlatform.Key.LeftControl, "shift" => OnePlatform.Key.LeftShift, _ => throw new ArgumentException(m) })];
            string name = parts[^1];
            OnePlatform.Key key = name.Length == 1 && char.IsLetter(name[0]) ? (OnePlatform.Key)((int)OnePlatform.Key.A + (char.ToLowerInvariant(name[0]) - 'a')) : Enum.Parse<OnePlatform.Key>(name);
            app.Press(key, modifiers);
            app.WaitIdle();
        }
    }
    if (args.SkipWhile(a => a != "--type").Skip(1).FirstOrDefault() is { } typed)
    {
        app.Type(typed);
        app.WaitIdle();
    }
    if (args.SkipWhile(a => a != "--then").Skip(1).FirstOrDefault() is { } then)
    {
        Console.WriteLine(Run(then));
    }
    foreach (string entry in app.Log)
    {
        Console.Error.WriteLine("page: " + entry);
    }
    return 0;
}

if (args.Contains("--timing"))
{
    // Indicative timing: when the editors were ready on the page's clock, and how long the typed characters took (100, or --chars N), as the page's own clock saw them.
    string Run(string code) => app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate(code));
    Console.WriteLine("ready: " + Run("JSON.stringify({ readyAt: window.__readyAt })"));
    app.ClickAt(200, 70);
    app.WaitIdle();
    double start = double.Parse(Run("String(performance.now())"), System.Globalization.CultureInfo.InvariantCulture);
    // --chars N types N characters instead of 100.
    int charIndex = Array.IndexOf(args, "--chars");
    int chars = charIndex >= 0 && charIndex + 1 < args.Length ? int.Parse(args[charIndex + 1], System.Globalization.CultureInfo.InvariantCulture) : 100;
    app.Type(string.Concat(Enumerable.Repeat("abcdefghij", (chars + 9) / 10))[..chars]);
    app.WaitIdle();
    Console.WriteLine("typed: " + Run("JSON.stringify({ start: " + start.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", lastActivity: window.__lastActivity(), length: window.__views['main-editor'].state.doc.length })"));
    return 0;
}

if (args.Contains("--csharp"))
{
    // The editor C# makes: a transaction, a selection and what the update listener saw.
    using var editor = CSharpEditor.CreateAsync(app.Driver).GetAwaiter().GetResult();
    editor.InsertAsync(5, "!").GetAwaiter().GetResult();
    editor.SelectAsync(0, 5).GetAwaiter().GetResult();
    Console.WriteLine(editor.Text.Replace("\n", "|"));
    Console.WriteLine(editor.View.State.Selection.Main.From + "-" + editor.View.State.Selection.Main.To);
    Console.WriteLine(string.Join("; ", editor.Updates));
    foreach (string entry in app.Log)
    {
        Console.Error.WriteLine("page: " + entry);
    }
    return 0;
}

if (headless || capture is not null)
{
    try
    {
        Tour.RunAsync(app.Driver, Console.WriteLine, capture).GetAwaiter().GetResult();
    }
    finally
    {
        Console.Error.WriteLine("errors: " + app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate("JSON.stringify(window.__errors)")));
        foreach (string entry in app.Log)
        {
            Console.Error.WriteLine("page: " + entry);
        }
    }
    return 0;
}

app.Host.Run();
return 0;
