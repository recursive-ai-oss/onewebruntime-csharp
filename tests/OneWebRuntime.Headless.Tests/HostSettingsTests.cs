using System;
using System.Linq;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>What the host says about the device and the page, at the start and while the page is open.</summary>
public sealed class HostSettingsTests
{
    private static HeadlessPage Open(string html, NavigatorInfo? navigator = null, PageSettings? settings = null, GeolocationSource? geolocation = null,
        IPermissionPrompt? permissions = null)
    {
        var files = new MapResolver().Add("/index.html", html);
        HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/index.html"),
            new HeadlessOptions { Resolver = files, Navigator = navigator, Settings = settings, Geolocation = geolocation, Permissions = permissions });
        page.RunUntilIdle();
        return page;
    }

    private static string Eval(HeadlessPage page, string script)
    {
        string result = page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));
        page.RunUntilIdle();
        return result;
    }

    private static string Log(HeadlessPage page) => string.Join("|", page.Console.Select(m => m.Text));

    [Theory]
    [InlineData(0, "false,false,false,undefined,NotSupportedError")]
    [InlineData(5, "true,true,true,object,TouchEvent")]
    public void Touch_handler_attributes_are_there_only_with_touch_input(int points, string expected)
    {
        using HeadlessPage page = Open("<div id=d></div>", new NavigatorInfo { MaxTouchPoints = points });
        Assert.Equal(expected, Eval(page, """
            [window, document, d].map(o => 'ontouchstart' in o).concat(typeof d.ontouchend,
              (() => { try { return document.createEvent('TouchEvent').constructor.name; } catch (e) { return e.name; } })()).join()
            """));
    }

    [Fact]
    public void Settings_change_while_the_page_is_open_and_workers_see_them()
    {
        var navigator = new NavigatorInfo { Language = "de-DE" };
        var settings = new PageSettings();
        using HeadlessPage page = Open("""
            <script>
              addEventListener('languagechange', () => console.log('language'));
              screen.orientation.onchange = () => console.log('turned ' + screen.orientation.type);
              window.report = () => [navigator.userAgent, navigator.languages.join(), navigator.maxTouchPoints, screen.width, screen.availHeight,
                screen.orientation.angle, devicePixelRatio, new Intl.NumberFormat().resolvedOptions().locale].join(';');
              window.ask = () => {
                const w = new Worker(URL.createObjectURL(new Blob(['postMessage(navigator.userAgent + ";" + navigator.language)'])));
                w.onmessage = e => console.log('worker ' + e.data);
              };
            </script>
            """, navigator, settings);
        Assert.EndsWith(";de-DE;0;800;600;0;1;de-DE", Eval(page, "report()"), StringComparison.Ordinal);

        page.RunOnLoop(() =>
        {
            navigator.UserAgent = "Phone";
            navigator.Language = "fr-FR";
            navigator.MaxTouchPoints = 5;
            settings.ScreenWidth = 390;
            settings.ScreenHeight = 844;
            settings.ScreenOrientation = OrientationType.PortraitSecondary;
            settings.ScreenAngle = 180;
            settings.DevicePixelRatio = 3;
            page.Script.HostSettingsChanged();
            return true;
        });
        page.RunUntilIdle();

        // Intl keeps the locale the engine first asked for.
        Assert.Equal("Phone;fr-FR;5;390;844;180;3;de-DE", Eval(page, "report()"));
        Eval(page, "ask()");
        Assert.Equal("language|turned portrait-secondary|worker Phone;fr-FR", Log(page));
    }

    [Fact]
    public void A_page_without_scripting_runs_nothing_of_its_own_and_shows_noscript()
    {
        using HeadlessPage page = Open("""
            <body onload="console.log('load')"><script>console.log('script')</script>
            <noscript><p id=n style="height: 30px; margin: 0">off</p></noscript><a id=a href="javascript:console.log('url')" onclick="console.log('click')">x</a>
            """, settings: new PageSettings { ScriptingEnabled = false });
        // What the host evaluates still runs.
        Assert.Equal("30", Eval(page, "document.getElementById('n').offsetHeight"));
        Eval(page, "document.getElementById('a').click()");
        Assert.Equal("", Log(page));
    }

    [Fact]
    public void Print_media_applies_to_an_open_page_and_back()
    {
        using HeadlessPage page = Open("<style>p { height: 10px } @media print { p { height: 40px } }</style><input id=i><p>x</p>"
            + "<script>matchMedia('print').addEventListener('change', e => console.log('print ' + e.matches))</script>");
        Eval(page, "document.getElementById('i').value = 'kept'");
        string Height() => Eval(page, "document.querySelector('p').offsetHeight + ' ' + document.getElementById('i').value");
        void Show(MediaType type) => page.RunOnLoop(() =>
        {
            GC.Collect();
            page.Media.Features = page.Media.Features with { Type = type };
            return true;
        });

        Assert.Equal("10 kept", Height());
        Show(MediaType.Print);
        page.RunUntilIdle();
        Assert.Equal("40 kept", Height());
        Show(MediaType.Screen);
        page.RunUntilIdle();
        Assert.Equal("10 kept", Height());
        // The list nobody held heard both.
        Assert.Equal("print true|print false", Log(page));
    }

    [Fact]
    public void Geolocation_answers_from_the_host()
    {
        var source = new GeolocationSource { Position = new GeolocationReading(51.5, -0.1, 10) { Altitude = 5 } };
        var permissions = new PermissionStore { DefaultState = PermissionState.Granted };
        using HeadlessPage page = Open("""
            <script>
              window.watch = navigator.geolocation.watchPosition(
                p => console.log([p.coords.latitude, p.coords.longitude, p.coords.accuracy, p.coords.altitude, p.coords.speed, p.toJSON().coords.latitude].join()),
                e => console.log('error ' + e.code + ' ' + (e.code === e.POSITION_UNAVAILABLE)));
            </script>
            """, geolocation: source, permissions: permissions);
        page.RunOnLoop(() => source.Position = null);
        page.RunUntilIdle();
        permissions.Set("geolocation", PermissionState.Denied);
        page.RunOnLoop(() =>
        {
            source.Refresh();
            return true;
        });
        page.RunUntilIdle();
        Eval(page, "navigator.geolocation.clearWatch(watch)");
        page.RunOnLoop(() => source.Position = new GeolocationReading(1, 2, 3));
        page.RunUntilIdle();

        Assert.Equal("51.5,-0.1,10,5,,51.5|error 2 true|error 1 false", Log(page));
    }
}
