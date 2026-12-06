# Speed rows

BenchmarkDotNet rows that run the same script on a fresh document in two engines: OneWebRuntime (a `ScriptingContext` over a `MutableDocument`, on a manual clock and host context, as an app window has it) and AngleSharp with its Jint scripting package, the fastest managed .NET DOM-and-script combination to compare with. The comparators are used only through their public API as their documentation shows it (`Configuration.Default.WithJs()`, `OpenAsync`, `ExecuteScript`); nothing here reads or unpacks them.

## Pins

| Package | Version |
|---|---|
| AngleSharp | 1.11.0 |
| AngleSharp.Js | 1.3.0 |
| Jint | 4.18.2 |
| BenchmarkDotNet | 0.15.8 |

The versions live in `Directory.Packages.props`; a bump re-runs every row.

## Rows

One document of about 100 KB (`Corpus.Html`, generated: 90 sections of list items with links, labels and attributes) and one script per row (`Corpus.Rows`). Each script defines `run()` and returns a number; `--verify` runs every row once on both engines and shows both answers, which must be equal (a row that does different work on the two engines compares nothing). A row the comparator cannot run is left out of the timings and named on standard error.

| Row | What the script does |
|---|---|
| `ParseScript` | `new DOMParser().parseFromString` of the 100 KB document, then `getElementsByTagName('li')` |
| `QuerySelectorAll` | four selectors (descendant and child combinators, attribute, `:nth-child`, id) 20 times over the document |
| `CreateElements10k` | 10,000 `createElement` + `textContent` + `appendChild` |
| `InnerHtml` | ten sets of a 500-element `innerHTML` string, each followed by a get |
| `AttributesAndClassList` | `setAttribute`, `classList.add/toggle/contains/remove`, `getAttribute`, `removeAttribute` over every list item, five times |
| `Events10k` | 101 listeners (100 targets and their parent), 10,000 bubbling `dispatchEvent` calls |
| `TextContentWalk` | a `firstChild`/`nextSibling` walk summing text lengths, and `textContent` of the body |
| `TemplateRender` | what a framework does: build 300 rows of three elements with a listener, then 20 re-renders that set text, an attribute and a class |

Separate classes, not script rows: `ParseNative` (both parsers called from C#, no script) and `Startup` (a blank document, a realm and a first evaluation, which the rows leave out).

## Method

- Each measured iteration is one run of a row on a **new** document and realm, made outside the timing (`IterationSetup`), followed by a full blocking collection, also outside the timing, so the garbage of the previous document is never collected inside a timed run. Ten warm-up iterations come first and also use new documents. 15 measured iterations (`RunStrategy.Monitoring`, one invocation each), in this process (`InProcessNoEmitToolchain`).
- Both engines run under the same runtime settings, set in the project file: workstation non-concurrent GC (no background collection thread during a run) and `TieredCompilationQuickJit` off, so the engines' own code is compiled fully optimized on first call. With the quick tier, a run that lasts tens of milliseconds can still be executing unoptimized code after the warm-up, and the engine that reaches its final tier later looks slower for reasons that have nothing to do with the work. (A QuerySelectorAll row measured 24 ms against 8.7 ms that way; the same row now gives about 6.6 ms against 6.8 ms.)
- The ratio column is OneWebRuntime over AngleSharp (AngleSharp is the baseline): below 1 is faster. `[MemoryDiagnoser]` reports allocations per run.
- OneWebRuntime's run includes what a page's script task ends with: the microtask checkpoint and the commit to the document.
- Record the machine, CPU, core count and load before, during and after, the SDK and runtime, and that the lease was alone on the machine (a `bench` class lease) for rows that are to be quoted. A run on a shared or loaded machine is indicative only and is labelled so.

```
dotnet run -c Release --project bench/OneWebRuntime.Bench -- --verify
dotnet run -c Release --project bench/OneWebRuntime.Bench -- --rows                      all rows, two rounds, with the spread
dotnet run -c Release --project bench/OneWebRuntime.Bench -- --filter '*Rows*' --artifacts <dir>
dotnet run -c Release --project bench/OneWebRuntime.Bench -- --filter '*ParseNative*' '*Startup*' --artifacts <dir>
dotnet run -c Release --project bench/OneWebRuntime.Bench -- --probe script.js [KB]     one timed run of a script, with first-chance exception and allocation counts
```

`--rows [--rounds R] [--runs N] [ROW...]` is the quick way to see the whole table, ours and AngleSharp in one process: per engine it warms until the median of the last five runs is within 10% of the five before (10 to 60 runs), then times N runs (default 20) on new documents after a full collection, and prints median, minimum, allocation per run, the ratio of medians, and over R rounds (default 2, the engine order alternating) the spread of each ratio. It is indicative; quoted rows come from the BenchmarkDotNet classes.

`--self ROW|FILE [N] [--alloc] [--anglesharp]` runs one row (or a script file that defines `run()`) N times on fresh documents on one engine and prints the median and minimum time and the allocation per run, with `--alloc` the types the runtime attributes the allocation to; `--ecma` times the script engine's host operations, the mutable document and `innerHTML` on their own, called from C#. Both are for tuning, not for quoting.

`--filter '*Rows*Events10k*'` runs one row; any other BenchmarkDotNet option works.

## CodeMirror (information)

The sample editor reports when its 2,000-line editor was ready and how long typing took, read from the page's own clock: `dotnet run -c Release --project samples/EditorApp -- --headless --timing --chars 1000` (it needs the npm packages the sample's build resolves). Chrome's number for the same trace is in `testdata/oracle/codemirror/run-timing.sh`. Neither is a gate.
