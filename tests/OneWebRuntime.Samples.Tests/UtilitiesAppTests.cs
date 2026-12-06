using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Proxies;
using UtilitiesApp;
using UtilitiesApp.Js;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Corpus.Entries;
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





    // The tests every backend runs live in tests/Corpus/UtilitiesCorpus.cs; each gets a freshly mounted window here and a freshly loaded page in the browser.
    private static async Task Run(string name)
    {
        using var app = Start();
        await UtilitiesCorpus.Cases.Single(c => c.Name == name).Run(app.Driver);
    }

    [Fact]
    public Task The_pages_style_sheet_is_read_through_the_resolver_and_applies_to_the_form_the_script_builds() => Run("The_pages_style_sheet_is_read_through_the_resolver_and_applies_to_the_form_the_script_builds");

    [Fact]
    public Task The_tour_fills_the_form_with_the_windows_input_and_date_fns_and_zod_answer_in_the_page() => Run("The_tour_fills_the_form_with_the_windows_input_and_date_fns_and_zod_answer_in_the_page");

    [Fact]
    public Task C_sharp_calls_date_fns_with_dates_formats_and_locales_and_the_dates_that_come_back_are_dates() => Run("C_sharp_calls_date_fns_with_dates_formats_and_locales_and_the_dates_that_come_back_are_dates");

    [Fact]
    public Task C_sharp_builds_a_zod_schema_parses_C_sharp_and_script_values_and_reads_the_issues_as_typed_values() => Run("C_sharp_builds_a_zod_schema_parses_C_sharp_and_script_values_and_reads_the_issues_as_typed_values");

    [Fact]
    public Task A_schema_the_page_defines_in_a_module_is_used_from_C_sharp_with_typed_input_and_output() => Run("A_schema_the_page_defines_in_a_module_is_used_from_C_sharp_with_typed_input_and_output");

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

    private static double Eval(UtilitiesAppHost app, string script) =>
        double.Parse(app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate(script)), System.Globalization.CultureInfo.InvariantCulture);
}
