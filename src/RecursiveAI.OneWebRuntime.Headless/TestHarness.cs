using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Headless;

/// <summary>The status of one subtest, as testharness.js reports it.</summary>
public enum SubtestStatus
{
    /// <summary>The test passed.</summary>
    Pass,
    /// <summary>An assertion failed or the test threw.</summary>
    Fail,
    /// <summary>The test did not finish before the timeout.</summary>
    Timeout,
    /// <summary>The test never started because the file ended or timed out first.</summary>
    NotRun,
    /// <summary>The test says the platform lacks a feature it needs.</summary>
    PreconditionFailed,
}

/// <summary>The status of a whole test file, as testharness.js reports it (or <see cref="Timeout"/> when the page never reported).</summary>
public enum HarnessStatus
{
    /// <summary>The file ran to completion; read the subtests.</summary>
    Ok,
    /// <summary>An error outside any test (an uncaught exception, a bad <c>setup()</c>).</summary>
    Error,
    /// <summary>The file did not complete before the timeout.</summary>
    Timeout,
    /// <summary>The file says the platform lacks a feature it needs.</summary>
    PreconditionFailed,
}

/// <summary>The result of one subtest.</summary>
/// <param name="Name">The name the test was given.</param>
/// <param name="Status">How it ended.</param>
/// <param name="Message">The failure message; empty when there is none.</param>
/// <param name="Stack">The stack of the failure when the harness recorded one; empty otherwise.</param>
public sealed record SubtestResult(string Name, SubtestStatus Status, string Message, string Stack);

/// <summary>The result of a test file: the harness status and every subtest in the order the harness completed them.</summary>
/// <param name="Status">The harness status.</param>
/// <param name="Message">The harness message; for <see cref="HarnessStatus.Timeout"/> the reason the run stopped.</param>
/// <param name="Stack">The harness stack when it recorded one; empty otherwise.</param>
/// <param name="Subtests">Every subtest result, including ones reported only when the file completed.</param>
public sealed record HarnessResult(HarnessStatus Status, string Message, string Stack, IReadOnlyList<SubtestResult> Subtests);

/// <summary>How a test file is run by <see cref="TestHarnessRun"/>.</summary>
public sealed class TestHarnessOptions
{
    /// <summary>
    /// Called on the page's thread for each subtest as testharness.js completes it (<c>add_result_callback</c>), before the file is
    /// done. A subtest the harness only marks when the file ends (not run, timed out) is reported just before completion. Default none.
    /// </summary>
    public Action<SubtestResult>? OnSubtestResult { get; init; }

    /// <summary>
    /// The most virtual time the file may run, in milliseconds. Default: the file's own timeout (10 s, or 60 s when the document has
    /// <c>&lt;meta name=timeout content=long&gt;</c>) times <see cref="TimeoutMultiplier"/>, plus 5 s, so that testharness.js's own
    /// timeout fires first and reports its subtests. A file that sets <c>explicit_timeout</c> relies on this limit alone.
    /// </summary>
    public double? TimeoutMilliseconds { get; init; }

    /// <summary>Scales the default of <see cref="TimeoutMilliseconds"/> for slow files, as WPT's timeout multiplier does. Default 1.</summary>
    public double TimeoutMultiplier { get; init; } = 1;

    /// <summary>
    /// What answers <c>test_driver</c> calls (see <see cref="ITestDriver"/>). Default: a <see cref="PageTestDriver"/> over the page's
    /// input. Needs <c>/resources/testdriver-vendor.js</c> to be served as <see cref="TestDriverScript.Source"/>.
    /// </summary>
    public ITestDriver? Driver { get; init; }

    /// <summary>
    /// Whether testharness.js renders its result table into the page (its <c>output</c> setting). Default false: results go to the
    /// callbacks, as a runner expects, and the page needs no layout for them.
    /// </summary>
    public bool RenderOutput { get; init; }
}

/// <summary>
/// Runs a testharness.js test file on a <see cref="HeadlessPage"/>: loads it, reports each subtest as it completes and the file's
/// completion, on the page's virtual clock, so a hung test times out in no real time.
/// </summary>
/// <remarks>
/// <para>The caller serves testharness.js and testharnessreport.js unmodified through the resolver (and, for tests that use
/// <c>test_driver</c>, testdriver.js unmodified plus <c>/resources/testdriver-vendor.js</c> with the text of
/// <see cref="TestDriverScript.Source"/>). The hooks are installed as the page's script runs: the first time a script defines
/// <c>add_result_callback</c>, <c>add_completion_callback</c> or <c>setup</c> on the global, the run registers its own callbacks.
/// Nothing in the file is rewritten.</para>
/// <para>Threading: as <see cref="HeadlessPage"/>, one thread.</para>
/// </remarks>
public sealed class TestHarnessRun : IDisposable
{
    // Installed before any script runs. testharness.js has defined its API once the script element that carries it has run, so the
    // run's callbacks are registered then (raised after every classic script element has run, before the parser goes on). Nothing is
    // registered before the harness can accept it.
    private const string Bootstrap = """
        (function (report, render) {
          'use strict';
          const text = function (v) { return v === null || v === undefined ? '' : String(v); };
          const seen = new Set();
          const one = function (t) { seen.add(t); report('subtest', text(t.name), text(t.status), text(t.message), text(t.stack)); };
          let hooked = false;
          const ensure = function () {
            if (hooked || typeof globalThis.add_completion_callback !== 'function' || typeof globalThis.add_result_callback !== 'function' || typeof globalThis.setup !== 'function') { return; }
            hooked = true;
            // The harness renders a result table into the page unless told not to, as a wptrunner report script does.
            if (!render) { globalThis.setup({ output: false }); }
            globalThis.add_result_callback(one);
            globalThis.add_completion_callback(function (tests, harness) {
              for (const t of tests) { if (!seen.has(t)) { one(t); } }
              report('complete', text(harness.status), text(harness.message), text(harness.stack), '');
            });
          };
          return ensure;
        })
        """;

    // The content of the first <meta name=timeout> (testharness.js reads the same element to pick its timeout).
    private static string? MetaTimeoutContent(MutableNode node)
    {
        for (MutableNode c = node.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Element && c.LocalName == "meta" && c.GetAttribute("name") == "timeout")
            {
                return c.GetAttribute("content");
            }
            if (MetaTimeoutContent(c) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    private readonly TestHarnessOptions _options;
    private readonly List<SubtestResult> _subtests = [];
    private HarnessResult? _complete;
    private Exception? _callbackFailure;
    private JsValue _ensure;

    private TestHarnessRun(HeadlessPage page, TestHarnessOptions options)
    {
        Page = page;
        _options = options;
    }

    /// <summary>The page the file runs in: capture it, read its console, or inspect its document after <see cref="Run"/>.</summary>
    public HeadlessPage Page { get; }

    /// <summary>
    /// Loads the test file at <paramref name="url"/> and runs it until <c>load</c> (the file's tests may still be running). Call
    /// <see cref="Run"/> to run it to completion.
    /// </summary>
    /// <param name="url">The test's address.</param>
    /// <param name="options">How to make the page. <see cref="HeadlessOptions.BeforeScripts"/> still runs, after the harness is wired.</param>
    /// <param name="harness">How to run the file; defaults apply when null.</param>
    /// <param name="cancellationToken">Cancels the request for the document.</param>
    /// <exception cref="Host.ResourceResolverException">The resolver failed the document.</exception>
    public static TestHarnessRun Load(Uri url, HeadlessOptions options, TestHarnessOptions? harness = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(options);
        harness ??= new TestHarnessOptions();
        TestHarnessRun? run = null;
        Action<HeadlessPage>? userBefore = options.BeforeScripts;
        var wired = new HeadlessOptions
        {
            Resolver = options.Resolver,
            Clock = options.Clock,
            Width = options.Width,
            Height = options.Height,
            DevicePixelRatio = options.DevicePixelRatio,
            Console = options.Console,
            Fonts = options.Fonts,
            StepBudget = options.StepBudget,
            ResolverWaitMilliseconds = options.ResolverWaitMilliseconds,
            InitScripts = options.InitScripts,
            FrameIntervalMilliseconds = options.FrameIntervalMilliseconds,
            Clipboard = options.Clipboard,
            Permissions = options.Permissions,
            BeforeScripts = page =>
            {
                run = new TestHarnessRun(page, harness);
                run.Install();
                userBefore?.Invoke(page);
            },
        };
        HeadlessPage loaded = HeadlessPage.Load(url, wired, cancellationToken);
        return run!.Page == loaded ? run : throw new InvalidOperationException("The page was not the one the harness was installed on.");
    }

    private void Install()
    {
        JsRealm js = Page.Script.Realm.Js;
        JsObject report = js.NewFunction("report", 5, (_, args) =>
        {
            try
            {
                Receive(Arg(args, 0), Arg(args, 1), Arg(args, 2), Arg(args, 3), Arg(args, 4));
            }
            catch (Exception e) when (e is not (JsException or JsLimitException))
            {
                // A callback of the caller failed: keep the first failure and rethrow it from Run, not into the page's test.
                _callbackFailure ??= e;
            }
            return default;
        });
        JsValue boot = js.Evaluate(Bootstrap, "owr-testharness-hooks.js");
        _ensure = js.Call(boot, default, JsValue.FromObject(report), JsValue.FromBoolean(_options.RenderOutput));
        Page.Script.Scripts!.ClassicScriptRan += _ => js.Call(_ensure, default);
        if (_options.Driver is { } driver)
        {
            TestDriverBridge.Install(Page, driver);
        }
        else
        {
            TestDriverBridge.Install(Page, new PageTestDriver(Page));
        }
    }

    private static string Arg(ReadOnlySpan<JsValue> args, int i) => i < args.Length && args[i].IsString ? args[i].AsString : "";

    private void Receive(string kind, string a, string b, string c, string d)
    {
        if (kind == "subtest")
        {
            var result = new SubtestResult(a, SubtestStatusOf(b), c, d);
            _subtests.Add(result);
            _options.OnSubtestResult?.Invoke(result);
        }
        else
        {
            // testharness.js reports the stack on the harness status as the fourth argument.
            _complete = new HarnessResult(HarnessStatusOf(a), b, c, _subtests.ToArray());
        }
    }

    private static SubtestStatus SubtestStatusOf(string code) => code switch
    {
        "0" => SubtestStatus.Pass,
        "2" => SubtestStatus.Timeout,
        "3" => SubtestStatus.NotRun,
        "4" => SubtestStatus.PreconditionFailed,
        _ => SubtestStatus.Fail,
    };

    private static HarnessStatus HarnessStatusOf(string code) => code switch
    {
        "0" => HarnessStatus.Ok,
        "2" => HarnessStatus.Timeout,
        "3" => HarnessStatus.PreconditionFailed,
        _ => HarnessStatus.Error,
    };

    /// <summary>The limit <see cref="Run"/> uses when <see cref="TestHarnessOptions.TimeoutMilliseconds"/> is not set.</summary>
    public double DefaultTimeoutMilliseconds
    {
        get
        {
            string? kind = MetaTimeoutContent(Page.Document.Root);
            double harness = string.Equals(kind, "long", StringComparison.Ordinal) ? 60_000 : 10_000;
            return (harness * _options.TimeoutMultiplier) + 5_000;
        }
    }

    /// <summary>
    /// Runs the page on its clock until the file completes or the virtual time limit passes. The result has the harness status and every
    /// subtest. A page that stops with nothing left to do before reporting, or that passes the limit, gives
    /// <see cref="HarnessStatus.Timeout"/> with the reason and what it logged to the console as the message; subtests that had completed
    /// are still listed.
    /// </summary>
    /// <exception cref="Exception">The first exception a caller's <see cref="TestHarnessOptions.OnSubtestResult"/> threw.</exception>
    public HarnessResult Run()
    {
        double limit = _options.TimeoutMilliseconds ?? DefaultTimeoutMilliseconds;
        RunResult r = Page.RunUntil(() => _complete is not null || _callbackFailure is not null, limit);
        if (_callbackFailure is { } failure)
        {
            throw new InvalidOperationException("A subtest result callback failed.", failure);
        }
        if (_complete is { } done)
        {
            return done;
        }
        string reason = r.Reason switch
        {
            StopReason.Idle => "the page went idle without completing",
            StopReason.TimeLimit => "virtual time limit of " + (limit / 1000).ToString(CultureInfo.InvariantCulture) + " s reached",
            StopReason.StepBudget => "step budget reached (the page keeps producing work)",
            _ => r.Reason.ToString(),
        };
        string said = Said();
        return new HarnessResult(HarnessStatus.Timeout, said.Length > 0 ? reason + "; " + said : reason, "", _subtests.ToArray());
    }

    // An error value as text: its display string and, when it has one, its stack.
    private static string Describe(JsRealm js, JsValue value)
    {
        string text = js.ToDisplayString(value);
        if (value.AsObject is { } o && js.Get(o, "stack") is { IsString: true } stack)
        {
            text += " " + stack.AsString.ReplaceLineEndings(" / ");
        }
        return text;
    }

    // What the page said before it stopped is the quickest way to see why it never reported.
    private string Said()
    {
        var parts = new List<string>();
        foreach (ErrorReport e in Page.UncaughtErrors)
        {
            if (parts.Count == 2)
            {
                break;
            }
            string thrown = "";
            if (e.Value is { } value)
            {
                thrown = " [" + Page.RunOnLoop(() => Describe(Page.Script.Realm.Js, value)) + "]";
            }
            parts.Add("uncaught: " + e.Message + thrown + " (" + e.Source + ":" + e.Line.ToString(CultureInfo.InvariantCulture) + ")");
        }
        foreach (var m in Page.Console)
        {
            if (parts.Count >= 4)
            {
                break;
            }
            if (m.Level == Host.ConsoleLevel.Error)
            {
                parts.Add("console: " + m.Text);
            }
        }
        string text = string.Join(" | ", parts);
        return text.Length > 900 ? text[..900] : text;
    }

    /// <summary>Releases the page.</summary>
    public void Dispose() => Page.Dispose();
}
