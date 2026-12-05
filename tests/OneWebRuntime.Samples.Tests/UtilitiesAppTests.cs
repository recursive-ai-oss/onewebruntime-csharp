using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Proxies;
using UtilitiesApp;
using UtilitiesApp.Js;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The booking-form sample window, headless: date-fns and Zod from npm run the page, and C# calls both through the proxies generated from their declarations.</summary>
public sealed class UtilitiesAppTests
{
    private static UtilitiesAppHost Start(IClock? clock = null)
    {
        var app = UtilitiesAppHost.Start(headless: true, clock: clock);
        app.Mount();
        return app;
    }

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    private static string[] Errors(JsonNode facts) => [.. facts["errors"]!.AsArray().Select(e => e![0]!.GetValue<string>() + "=" + e[1]!.GetValue<string>())];

    [Fact]
    public void The_pages_style_sheet_is_read_through_the_resolver_and_applies_to_the_form_the_script_builds()
    {
        using var app = Start();
        var form = app.Web.Document.QuerySelector("form")!;
        var style = app.Web.Window.GetComputedStyle(form);
        // Shell.css is linked from the head; its rules reach elements that script made.
        Assert.NotNull(app.Web.Document.QuerySelector("link[rel=stylesheet][href='/app/shell.css']"));
        Assert.Equal("grid", style.GetPropertyValue("display"));
        Assert.Equal("260px 260px", style.GetPropertyValue("grid-template-columns"));
    }

    [Fact]
    public void The_tour_fills_the_form_with_the_windows_input_and_date_fns_and_zod_answer_in_the_page()
    {
        using var app = Start();
        IReadOnlyList<string> lines = Tour.Run(app);
        Assert.Equal(Tour.Steps, lines.Select(l => l[..l.IndexOf(':')]));

        // Nothing is filled in: every field is wrong and Zod says so in the words the schema gave it.
        Assert.Equal(["name=Name needs at least 2 letters", "start=Pick a date", "end=Pick a date", "guests=Enter the number of guests"], Errors(Step(lines, "mounted")));
        Assert.Equal(["name=Name needs at least 2 letters", "start=Pick a date", "end=Pick a date", "guests=Enter the number of guests"], Errors(Step(lines, "short name")));
        Assert.Equal("A", Step(lines, "short name")["values"]!["name"]!.GetValue<string>());
        Assert.DoesNotContain("name=", string.Join(",", Errors(Step(lines, "name"))));

        // Dates: formatted by date-fns with the locale the select holds, and the distance from the page's fixed today (5 December 2026).
        Assert.Equal("Friday, December 11th, 2026 \u2192 December 14th, 2026, 3 nights, in 6 days", Step(lines, "dates")["summary"]!.GetValue<string>());
        Assert.Equal(["guests=Enter the number of guests"], Errors(Step(lines, "dates")));
        Assert.Empty(Errors(Step(lines, "guests")));
        Assert.Equal("Freitag, 11. Dezember 2026 \u2192 14. Dezember 2026, 3 nights, in 6 Tagen", Step(lines, "german")["summary"]!.GetValue<string>());
        Assert.Equal("vendredi 11 d\u00e9cembre 2026 \u2192 14 d\u00e9cembre 2026, 3 nights, dans 6 jours", Step(lines, "french")["summary"]!.GetValue<string>());

        // Cross-field and date rules are Zod refinements with their own paths.
        Assert.Equal(["end=Leave after you arrive"], Errors(Step(lines, "end before start")));
        Assert.Equal(["end"], Step(lines, "end before start")["invalid"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(["start=Arrival is in the past"], Errors(Step(lines, "past arrival")));

        // Submit: a valid form is booked, an invalid one lists its problems.
        Assert.Equal("Booked for 2 on December 11th, 2026", Step(lines, "submitted")["result"]!.GetValue<string>());
        Assert.Equal(["guests=At most 8 guests"], Errors(Step(lines, "submitted invalid")));
        Assert.Equal("1 problems", Step(lines, "submitted invalid")["result"]!.GetValue<string>());
        Assert.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }

    [Fact]
    public void C_sharp_calls_date_fns_with_dates_formats_and_locales_and_the_dates_that_come_back_are_dates()
    {
        using var app = Start();
        var day = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);

        // Format and the others take a C# date where date-fns takes a Date; a locale is one of the package's own exports.
        Assert.Equal("2026-12-11", DateFns.Format(day, "yyyy-MM-dd"));
        Assert.Equal("Friday, December 11th, 2026", DateFns.Format(day, "PPPP"));
        Assert.Equal("Freitag, 11. Dezember 2026", DateFns.Format(day, "PPPP", new FormatOptions { Locale = DateFns.De }));
        Assert.Equal("vendredi 11 d\u00e9cembre 2026", DateFns.Format(day, "PPPP", new FormatOptions { Locale = DateFns.Fr }));
        Assert.Equal("de", DateFns.De.Code);

        // Distances: whole days, and words in the locale's language.
        Assert.Equal(6, DateFns.DifferenceInDays(day, AppModule.Today));
        Assert.Equal("in 6 days", DateFns.FormatDistance(day, AppModule.Today, new FormatDistanceOptions { AddSuffix = true }));
        Assert.Equal("in 6 Tagen", DateFns.FormatDistance(day, AppModule.Today, new FormatDistanceOptions { AddSuffix = true, Locale = DateFns.De }));

        // Dates come back as DateTimeOffset: the instant is the same one JavaScript's Date holds (ECMA-262 time value, milliseconds since the epoch).
        DateTimeOffset later = DateFns.AddDays<DateTimeOffset, DateTimeOffset>(day, 30);
        Assert.Equal(new DateTimeOffset(2027, 1, 10, 0, 0, 0, TimeSpan.Zero), later);
        Assert.Equal(day.ToUnixTimeMilliseconds(), DateFns.StartOfDay<DateTimeOffset, DateTimeOffset>(day).ToUnixTimeMilliseconds());

        // Parsing is date-fns's: a text and a format in, a date out; a text that does not fit gives an invalid date.
        DateTimeOffset parsed = DateFns.Parse<DateTimeOffset, DateTimeOffset>("11/12/2026", "dd/MM/yyyy", day);
        Assert.Equal(day, parsed);
        Assert.True(DateFns.IsValid(JsBridge.ToValue(parsed)));
        Assert.False(DateFns.IsValid(JsBridge.ToValue("not a date")));

        // A DateTime (any kind) is the same instant as its DateTimeOffset.
        Assert.Equal("2026-12-11", DateFns.Format((DateTimeOffset)new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), "yyyy-MM-dd"));
        Assert.Equal(day, AppModule.ReadDay("2026-12-11").ToUniversalTime());
        Assert.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }

    [Fact]
    public void Local_time_in_script_and_in_date_fns_follows_the_time_zone_of_the_hosts_clock()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 5, 18, 0, 0, TimeSpan.Zero)) { TimeZoneId = "America/Chicago" };
        using var app = Start(clock);

        // 5 December is standard time (UTC-6); the page's `today` is local midnight there, so its instant is 06:00 UTC.
        DateTimeOffset today = AppModule.Today;
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 6, 0, 0, TimeSpan.Zero), today);
        Assert.Equal("2026-12-05 00:00 -06:00", DateFns.Format(today, "yyyy-MM-dd HH:mm xxx"));
        Assert.Equal(360, Eval(app, "new Date(2026, 11, 5).getTimezoneOffset()"));

        // In July the same zone is on daylight time (UTC-5), from the same zone database.
        Assert.Equal(300, Eval(app, "new Date(2026, 6, 5).getTimezoneOffset()"));

        // `new Date()` reads the host's clock.
        Assert.Equal(clock.UtcNow.ToUnixTimeMilliseconds(), Eval(app, "Date.now()"));
        Assert.Equal("2026-12-05 12:00", DateFns.Format(clock.UtcNow, "yyyy-MM-dd HH:mm"));
    }

    [Fact]
    public void C_sharp_builds_a_zod_schema_parses_C_sharp_and_script_values_and_reads_the_issues_as_typed_values()
    {
        using var app = Start();

        // Primitive schemas: the output comes back as the C# type the caller names.
        Assert.Equal("Ada", ZodExports.String().Parse<string>("Ada"));
        Assert.Equal(5d, ZodExports.Number().Int().Parse<double>(5d));
        ZodResult<string> notAString = ZodExports.String().SafeParse<string>(42d);
        Assert.False(notAString.Success);
        Assert.Equal(["invalid_type"], notAString.Error!.Issues.Select(i => i.Code));
        Assert.Empty(notAString.Error.Issues[0].Path);

        // An object schema built in C# from other schemas, applied to a C# dictionary and to an object a script made.
        var person = ZodExports.Object(new Dictionary<string, object?>
        {
            ["name"] = ZodExports.String().Min(2, JsBridge.ToValue("Name is too short")),
            ["age"] = ZodExports.Number().Int().Min(0),
            ["tags"] = ZodExports.Array(ZodExports.String()),
        });
        ZodResult<JsValue> fine = person.SafeParse<JsValue>(new Dictionary<string, object?> { ["name"] = "Ada", ["age"] = 36d, ["tags"] = new List<string> { "a", "b" } });
        Assert.True(fine.Success);
        Assert.Null(fine.Error);

        JsValue bad = app.Web.Script.Engine.Evaluate("({ name: 'x', age: -1, tags: ['a', 7] })");
        ZodResult<JsValue> failed = person.SafeParse<JsValue>(bad);
        Assert.False(failed.Success);
        IReadOnlyList<ZodIssue> issues = failed.Error!.Issues;
        Assert.Equal(["too_small", "too_small", "invalid_type"], issues.Select(i => i.Code));
        Assert.Equal(["name", "age", "tags.1"], issues.Select(i => i.PathText));
        Assert.Equal("Name is too short", issues[0].Message);

        // The exception route: parse throws, and the exception carries Zod's error.
        JsException thrown = Assert.Throws<JsException>(() => ZodExports.String().Min(3).Parse<string>("ab"));
        Assert.Equal("ZodError", thrown.Message);
        Assert.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }

    [Fact]
    public void A_schema_the_page_defines_in_a_module_is_used_from_C_sharp_with_typed_input_and_output()
    {
        using var app = Start();
        var booking = new Booking { Name = "Ada", Start = "2026-12-11", End = "2026-12-14", Guests = 2 };
        ZodResult<Booking> ok = AppModule.BookingSchema.SafeParseRecord<Booking>(booking);
        Assert.True(ok.Success);
        Assert.Equal(("Ada", "2026-12-11", 2d), (ok.Data!.Name, ok.Data.Start, ok.Data.Guests));

        // The page's rules, in the page's words: C# gets the same messages the form shows.
        booking.Guests = 9;
        booking.End = "2026-12-10";
        booking.Start = "2026-11-30";
        ZodResult<Booking> failed = AppModule.BookingSchema.SafeParseRecord<Booking>(booking);
        Assert.False(failed.Success);
        Assert.Equal(["guests=At most 8 guests", "start=Arrival is in the past"], failed.Error!.Issues.Select(i => i.PathText + "=" + i.Message));
        booking.Guests = 2;
        Assert.Equal(["start=Arrival is in the past"], AppModule.BookingSchema.SafeParseRecord<Booking>(booking).Error!.Issues.Select(i => i.PathText + "=" + i.Message));
    }

    private static double Eval(UtilitiesAppHost app, string script) =>
        double.Parse(app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate(script)), System.Globalization.CultureInfo.InvariantCulture);
}
