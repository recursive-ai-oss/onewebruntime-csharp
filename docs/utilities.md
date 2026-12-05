# date-fns and Zod in a OneApp window

`samples/UtilitiesApp` is a booking form: a page that reads and shows its dates with date-fns, checks its fields with Zod and lists the errors, and C# code that calls both libraries through the proxies the generator wrote from their own declarations. It follows the other npm samples (`docs/chartjs.md`): `samples/UtilitiesApp.Elements` holds the `<JsPackage>` items (`date-fns` with `ProxyEntries="date-fns,date-fns/locale"`, and `zod`), the page's modules under `js/app/` and the declarations of the page's own module; `samples/UtilitiesApp` is the window.

- **The page** (`js/app/main.js`): name, arrive and leave date inputs, a guest count and a language. Every `input` and `change` runs `bookingSchema.safeParse` and writes the summary (`format(start, "PPPP", { locale })`, `differenceInCalendarDays`, `formatDistance(start, today, { locale, addSuffix: true })`) and the issues. `today` is a fixed local date (5 December 2026) so a trace and a test see the same distances.
- **The rules** (`js/app/schemas.js`, exported to C# as `AppModule.BookingSchema`): `z.object` with a name, two date strings checked by `parse(text, "yyyy-MM-dd", today)`, a guest count, and two `refine`s with their own paths (arrival not in the past, leave after arrive).
- **The tour** (`UtilitiesApp --headless --tour`): types into the name and guest fields with the window's input, sets the date inputs the way a picker would (the sample has no picker widget; it sets `value` and dispatches `input`), changes the language, submits twice. Every step prints `window.__facts()`: the field values, the summary, the errors with their paths, the invalid fields and the result line.

## From C#

```csharp
// date-fns: C# dates in, strings and C# dates out; a locale is one of the package's own exports.
var day = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
string text = DateFns.Format(day, "PPPP", new FormatOptions { Locale = DateFns.De });   // "Freitag, 11. Dezember 2026"
double days = DateFns.DifferenceInDays(day, AppModule.Today);                          // 6
DateTimeOffset later = DateFns.AddDays<DateTimeOffset, DateTimeOffset>(day, 30);

// Zod: build a schema, parse C# and script values, read the issues as typed values.
var person = ZodExports.Object(new Dictionary<string, object?>
{
    ["name"] = ZodExports.String().Min(2),
    ["age"] = ZodExports.Number().Int().Min(0),
});
ZodResult<JsValue> result = person.SafeParse<JsValue>(new Dictionary<string, object?> { ["name"] = "x", ["age"] = -1d });
foreach (ZodIssue issue in result.Error!.Issues) { /* issue.Code, issue.PathText, issue.Message */ }

// A schema the page defines in a module, with its output as the generated record.
ZodResult<Booking> booking = AppModule.BookingSchema.SafeParseRecord<Booking>(new Booking { Name = "Ada", Start = "2026-12-11", End = "2026-12-14", Guests = 2 });
```

## Dates between script and C#

A script `Date` is a time value: milliseconds since the epoch, UTC (ECMA-262 §21.4). Through a proxy it converts to and from `DateTimeOffset` and `DateTime` as an instant:

- C# to script: `DateTimeOffset` and `DateTime` become a `Date` of the same instant. A `DateTime` of kind `Utc` is taken as UTC, `Local` and `Unspecified` as local time of the machine (the way `DateTimeOffset(DateTime)` reads them).
- Script to C#: `DateTimeOffset` has offset zero; `DateTime` has kind `Utc`. An invalid `Date` (NaN) has no C# value: a non-nullable result throws `InvalidOperationException`, a nullable one is `null`. A time value outside years 1 to 9999 throws `InvalidCastException`.
- date-fns takes `Date | number | string`; the generated parameters are `Union<DateTimeOffset, double, string>`, and `DateTimeOffset` converts implicitly. Functions generic in the date type (`addDays<DateType, ResultDate>`) are called with the C# type for both.

## Time zones

`Date`'s local-time methods, `getTimezoneOffset()`, date-fns's `format` (`xxx`, `HH`) and `Intl.DateTimeFormat` without a `timeZone` read local time in the zone of the host's clock: `IClock.TimeZoneId`, an IANA id, default `UTC`. The offsets come from the engine's embedded time zone database, so one zone gives one answer on every machine. `ManualClock { TimeZoneId = "America/Chicago" }` sets it for a test; `SystemClock.Local` reads the machine's zone (a host that wants what a browser does passes it as `WebHost.Clock`); `SystemClock.Instance` stays on UTC so a page behaves the same everywhere.

## Zod's types

Zod's declarations compute a schema's output with `output<this>` and carry the type machinery in a third type parameter; a C# class cannot state either. The generator maps the library without error (the whole closure: schemas, checks, issues, the classic and core namespaces), and the chain a caller writes is typed (`ZodExports.String().Min(2)`, `ZodExports.Object(...)`, `Optional()`, `Refine(...)`), but a schema's `Parse` returns `JsValue` because its output type is not a C# type argument. `ZodSchemas.Parse<T>` and `SafeParse<T>` (in `samples/UtilitiesApp.Elements/Validation.cs`) take the output type from the caller and type what Zod reports: `ZodResult<T>` (`Success`, `Data`, `Error`), `ZodError.Issues`, and `ZodIssue` (`Code`, `Message`, `Path`, `PathText`). `SafeParseRecord<T>` is the same for an output that is a generated record. Parsing that fails with `Parse<T>` throws `JsException` named `ZodError`.

A schema is called as a function of its input, so input types are `object?` (a C# dictionary becomes a plain object, a list an array).

## What the generator needed

Two packages that generate into one namespace (the page's own module and Zod) shared types by C# name. Zod declares `_ZodType` and `ZodType` (both read `ZodType` in C#), and the two packages met them in different orders, so one package's `ZodType` was the other's `ZodType2` and the bases did not agree. A declaration now keeps the C# name the first package gave it, keyed by its enclosing namespaces and its name as written (`docs/proxies.md`, "Packages in one namespace").

## Comparison with Chrome

`testdata/oracle/utilities/run-compare.sh <work>` (with bash) runs `trace.json` on Chrome for Testing and on the sample's window, compares the facts of every step (`compare-facts.py`) and diffs captures at two steps. Both sides read local time in UTC (`TZ=UTC` for Chrome).
