using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Corpus;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Proxies;
using UtilitiesApp;
using UtilitiesApp.Js;

namespace RecursiveAI.OneWebRuntime.Corpus.Entries;

/// <summary>The booking-form sample window, headless: date-fns and Zod from npm run the page, and C# calls both through the proxies generated from their declarations.</summary>
public static class UtilitiesCorpus
{
    /// <summary>The shared tests of this entry; each gets a freshly mounted app.</summary>
    public static IReadOnlyList<CorpusCase> Cases { get; } =
    [
        new("The_pages_style_sheet_is_read_through_the_resolver_and_applies_to_the_form_the_script_builds", The_pages_style_sheet_is_read_through_the_resolver_and_applies_to_the_form_the_script_builds),
        new("The_tour_fills_the_form_with_the_windows_input_and_date_fns_and_zod_answer_in_the_page", The_tour_fills_the_form_with_the_windows_input_and_date_fns_and_zod_answer_in_the_page),
        new("C_sharp_calls_date_fns_with_dates_formats_and_locales_and_the_dates_that_come_back_are_dates", C_sharp_calls_date_fns_with_dates_formats_and_locales_and_the_dates_that_come_back_are_dates),
        new("C_sharp_builds_a_zod_schema_parses_C_sharp_and_script_values_and_reads_the_issues_as_typed_values", C_sharp_builds_a_zod_schema_parses_C_sharp_and_script_values_and_reads_the_issues_as_typed_values),
        new("A_schema_the_page_defines_in_a_module_is_used_from_C_sharp_with_typed_input_and_output", A_schema_the_page_defines_in_a_module_is_used_from_C_sharp_with_typed_input_and_output),
    ];

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    private static string[] Errors(JsonNode facts) => [.. facts["errors"]!.AsArray().Select(e => e![0]!.GetValue<string>() + "=" + e[1]!.GetValue<string>())];

    private static async Task The_pages_style_sheet_is_read_through_the_resolver_and_applies_to_the_form_the_script_builds(IAppDriver app)
    {
        var form = app.Document.QuerySelector("form")!;
        var style = app.Document.DefaultView!.GetComputedStyle(form);
        // Shell.css is linked from the head; its rules reach elements that script made.
        Expect.NotNull(app.Document.QuerySelector("link[rel=stylesheet][href='/app/shell.css']"));
        Expect.Equal("grid", style.GetPropertyValue("display"));
        Expect.Equal("260px 260px", style.GetPropertyValue("grid-template-columns"));
    }

    private static async Task The_tour_fills_the_form_with_the_windows_input_and_date_fns_and_zod_answer_in_the_page(IAppDriver app)
    {
        IReadOnlyList<string> lines = await Tour.RunAsync(app);
        Expect.Equal(Tour.Steps, lines.Select(l => l[..l.IndexOf(':')]));

        // Nothing is filled in: every field is wrong and Zod says so in the words the schema gave it.
        Expect.Equal(["name=Name needs at least 2 letters", "start=Pick a date", "end=Pick a date", "guests=Enter the number of guests"], Errors(Step(lines, "mounted")));
        Expect.Equal(["name=Name needs at least 2 letters", "start=Pick a date", "end=Pick a date", "guests=Enter the number of guests"], Errors(Step(lines, "short name")));
        Expect.Equal("A", Step(lines, "short name")["values"]!["name"]!.GetValue<string>());
        Expect.DoesNotContain("name=", string.Join(",", Errors(Step(lines, "name"))));

        // Dates: formatted by date-fns with the locale the select holds, and the distance from the page's fixed today (5 December 2026).
        Expect.Equal("Friday, December 11th, 2026 \u2192 December 14th, 2026, 3 nights, in 6 days", Step(lines, "dates")["summary"]!.GetValue<string>());
        Expect.Equal(["guests=Enter the number of guests"], Errors(Step(lines, "dates")));
        Expect.Empty(Errors(Step(lines, "guests")));
        Expect.Equal("Freitag, 11. Dezember 2026 \u2192 14. Dezember 2026, 3 nights, in 6 Tagen", Step(lines, "german")["summary"]!.GetValue<string>());
        Expect.Equal("vendredi 11 d\u00e9cembre 2026 \u2192 14 d\u00e9cembre 2026, 3 nights, dans 6 jours", Step(lines, "french")["summary"]!.GetValue<string>());

        // Cross-field and date rules are Zod refinements with their own paths.
        Expect.Equal(["end=Leave after you arrive"], Errors(Step(lines, "end before start")));
        Expect.Equal(["end"], Step(lines, "end before start")["invalid"]!.AsArray().Select(n => n!.GetValue<string>()));
        Expect.Equal(["start=Arrival is in the past"], Errors(Step(lines, "past arrival")));

        // Submit: a valid form is booked, an invalid one lists its problems.
        Expect.Equal("Booked for 2 on December 11th, 2026", Step(lines, "submitted")["result"]!.GetValue<string>());
        Expect.Equal(["guests=At most 8 guests"], Errors(Step(lines, "submitted invalid")));
        Expect.Equal("1 problems", Step(lines, "submitted invalid")["result"]!.GetValue<string>());
        Expect.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }

    private static async Task C_sharp_calls_date_fns_with_dates_formats_and_locales_and_the_dates_that_come_back_are_dates(IAppDriver app)
    {
        var day = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);

        // Format and the others take a C# date where date-fns takes a Date; a locale is one of the package's own exports.
        Expect.Equal("2026-12-11", DateFns.Format(day, "yyyy-MM-dd"));
        Expect.Equal("Friday, December 11th, 2026", DateFns.Format(day, "PPPP"));
        Expect.Equal("Freitag, 11. Dezember 2026", DateFns.Format(day, "PPPP", new FormatOptions { Locale = DateFns.De }));
        Expect.Equal("vendredi 11 d\u00e9cembre 2026", DateFns.Format(day, "PPPP", new FormatOptions { Locale = DateFns.Fr }));
        Expect.Equal("de", DateFns.De.Code);

        // Distances: whole days, and words in the locale's language.
        Expect.Equal(6, DateFns.DifferenceInDays(day, AppModule.Today));
        Expect.Equal("in 6 days", DateFns.FormatDistance(day, AppModule.Today, new FormatDistanceOptions { AddSuffix = true }));
        Expect.Equal("in 6 Tagen", DateFns.FormatDistance(day, AppModule.Today, new FormatDistanceOptions { AddSuffix = true, Locale = DateFns.De }));

        // Dates come back as DateTimeOffset: the instant is the same one JavaScript's Date holds (ECMA-262 time value, milliseconds since the epoch).
        DateTimeOffset later = DateFns.AddDays<DateTimeOffset, DateTimeOffset>(day, 30);
        Expect.Equal(new DateTimeOffset(2027, 1, 10, 0, 0, 0, TimeSpan.Zero), later);
        Expect.Equal(day.ToUnixTimeMilliseconds(), DateFns.StartOfDay<DateTimeOffset, DateTimeOffset>(day).ToUnixTimeMilliseconds());

        // Parsing is date-fns's: a text and a format in, a date out; a text that does not fit gives an invalid date.
        DateTimeOffset parsed = DateFns.Parse<DateTimeOffset, DateTimeOffset>("11/12/2026", "dd/MM/yyyy", day);
        Expect.Equal(day, parsed);
        Expect.True(DateFns.IsValid(JsBridge.ToValue(parsed)));
        Expect.False(DateFns.IsValid(JsBridge.ToValue("not a date")));

        // A DateTime (any kind) is the same instant as its DateTimeOffset.
        Expect.Equal("2026-12-11", DateFns.Format((DateTimeOffset)new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), "yyyy-MM-dd"));
        Expect.Equal(day, AppModule.ReadDay("2026-12-11").ToUniversalTime());
        Expect.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }

    private static async Task C_sharp_builds_a_zod_schema_parses_C_sharp_and_script_values_and_reads_the_issues_as_typed_values(IAppDriver app)
    {

        // Primitive schemas: the output comes back as the C# type the caller names.
        Expect.Equal("Ada", ZodExports.String().Parse<string>("Ada"));
        Expect.Equal(5d, ZodExports.Number().Int().Parse<double>(5d));
        ZodResult<string> notAString = ZodExports.String().SafeParse<string>(42d);
        Expect.False(notAString.Success);
        Expect.Equal(["invalid_type"], notAString.Error!.Issues.Select(i => i.Code));
        Expect.Empty(notAString.Error.Issues[0].Path);

        // An object schema built in C# from other schemas, applied to a C# dictionary and to an object a script made.
        var person = ZodExports.Object(new Dictionary<string, object?>
        {
            ["name"] = ZodExports.String().Min(2, JsBridge.ToValue("Name is too short")),
            ["age"] = ZodExports.Number().Int().Min(0),
            ["tags"] = ZodExports.Array(ZodExports.String()),
        });
        ZodResult<JsValue> fine = person.SafeParse<JsValue>(new Dictionary<string, object?> { ["name"] = "Ada", ["age"] = 36d, ["tags"] = new List<string> { "a", "b" } });
        Expect.True(fine.Success);
        Expect.Null(fine.Error);

        // The native test also feeds it an object a script made; both backends are given the same data as a dictionary here.
        var bad = new Dictionary<string, object?> { ["name"] = "x", ["age"] = -1d, ["tags"] = new List<object> { "a", 7d } };
        ZodResult<JsValue> failed = person.SafeParse<JsValue>(bad);
        Expect.False(failed.Success);
        IReadOnlyList<ZodIssue> issues = failed.Error!.Issues;
        Expect.Equal(["too_small", "too_small", "invalid_type"], issues.Select(i => i.Code));
        Expect.Equal(["name", "age", "tags.1"], issues.Select(i => i.PathText));
        Expect.Equal("Name is too short", issues[0].Message);

        // The exception route: parse throws, and the exception carries Zod's error.
        Exception thrown = Expect.Throws<Exception>(() => ZodExports.String().Min(3).Parse<string>("ab"));
        Expect.Contains("ZodError", thrown.Message);
        Expect.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }

    private static async Task A_schema_the_page_defines_in_a_module_is_used_from_C_sharp_with_typed_input_and_output(IAppDriver app)
    {
        var booking = new Booking { Name = "Ada", Start = "2026-12-11", End = "2026-12-14", Guests = 2 };
        ZodResult<Booking> ok = AppModule.BookingSchema.SafeParseRecord<Booking>(booking);
        Expect.True(ok.Success);
        Expect.Equal(("Ada", "2026-12-11", 2d), (ok.Data!.Name, ok.Data.Start, ok.Data.Guests));

        // The page's rules, in the page's words: C# gets the same messages the form shows.
        booking.Guests = 9;
        booking.End = "2026-12-10";
        booking.Start = "2026-11-30";
        ZodResult<Booking> failed = AppModule.BookingSchema.SafeParseRecord<Booking>(booking);
        Expect.False(failed.Success);
        Expect.Equal(["guests=At most 8 guests", "start=Arrival is in the past"], failed.Error!.Issues.Select(i => i.PathText + "=" + i.Message));
        booking.Guests = 2;
        Expect.Equal(["start=Arrival is in the past"], AppModule.BookingSchema.SafeParseRecord<Booking>(booking).Error!.Issues.Select(i => i.PathText + "=" + i.Message));
    }

    private static double Eval(IAppDriver app, string script) =>
        double.Parse(app.Evaluate(script), System.Globalization.CultureInfo.InvariantCulture);
}
