using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>
/// Pages that try to run a thread out of stack: script recursing to the engine's limit around DOM calls, DOM calls that run script again,
/// and deeply nested content. Running out of stack ends a .NET process and nothing can catch it, so every page runs in a process of its own.
/// The walks over nested content are this library's and are always tested. The recursion tests are explicit, because they test the
/// script engine and take minutes. Run them when the engine changes:
/// <c>OneWebRuntime.Headless.Tests -explicit only -class RecursiveAI.OneWebRuntime.Headless.Tests.StackDepthTests</c>.
/// </summary>
public sealed class StackDepthTests
{
    private const string Variable = "OWR_STACK_CASE";

    /// <summary>A DOM call made from a hot function with 300 locals, on the way down and on the way up of a recursion.</summary>
    [Theory(Explicit = true)]
    [MemberData(nameof(Recursions))]
    public Task Recursion_around_a_DOM_call(string operation, int nesting, int depth, int stackKilobytes) =>
        InChildAsync("recursion", operation, nesting, depth, stackKilobytes);

    /// <summary>A DOM call that runs script that makes the same call again, as deep as the engine lets it.</summary>
    [Theory(Explicit = true)]
    [MemberData(nameof(Reentries))]
    public Task DOM_calls_that_run_script_again(string operation, int stackKilobytes) =>
        InChildAsync("top", operation, 200, 0, stackKilobytes);

    /// <summary>No script recursion at all: only the content is deep, and reading it must neither overflow nor fail.</summary>
    [Theory]
    [MemberData(nameof(DeepContent))]
    public Task Deeply_nested_content(string operation, int stackKilobytes) =>
        InChildAsync("top", operation, 4000, 0, stackKilobytes);

    /// <summary>A DOM call at every level of a recursion through <c>toString</c>, which the engine runs without compiled code calling compiled code.</summary>
    [Theory(Explicit = true)]
    [MemberData(nameof(Conversions))]
    public Task Recursion_through_a_conversion_around_a_DOM_call(string operation, int stackKilobytes) =>
        InChildAsync("toString", operation, 200, 110, stackKilobytes);

    /// <summary>A hot recursion almost as deep as the engine allows that reads <c>innerText</c> over nested elements at every level.</summary>
    [Theory(Explicit = true)]
    [InlineData(1024)]
    [InlineData(1536)]
    [InlineData(8192)]
    [InlineData(16384)]
    public Task Reading_text_at_every_level_of_a_deep_recursion(int stackKilobytes) =>
        InChildAsync("reading", "innerText", 200, 9900, stackKilobytes);

    /// <summary>
    /// The script engine is first entered when .NET code has already used most of the thread's stack, so that it cannot have measured
    /// the thread from its top.
    /// </summary>
    [Theory(Explicit = true)]
    [MemberData(nameof(DeepEntries))]
    public Task The_engine_first_entered_deep_in_the_stack(string operation, int stackKilobytes, int kilobytesLeft) =>
        InChildAsync("entry", operation, 200, kilobytesLeft, stackKilobytes);

    /// <summary>
    /// A frame with an origin of its own runs on an engine of its own, on the page's thread: removing it from deep in the page's script
    /// runs the frame's unload handler, which recurses, inside the removal.
    /// </summary>
    [Theory(Explicit = true)]
    [InlineData(1024)]
    [InlineData(1536)]
    [InlineData(8192)]
    public Task A_second_engine_entered_from_deep_in_the_first(int stackKilobytes) =>
        InChildAsync("frame", "cheap", 200, 110, stackKilobytes);

    public static TheoryData<string, int, int> DeepEntries()
    {
        var data = new TheoryData<string, int, int>();
        foreach (int stack in new[] { 1536, 8192 })
        {
            foreach (int left in new[] { 700, 500, 350, 250 })
            {
                data.Add("cheap", stack, left);
                data.Add("innerText", stack, left);
                data.Add("redispatch", stack, left);
            }
        }
        return data;
    }

    private static readonly int[] Stacks = [1024, 1536, 8192];

    // The smallest sizes hosts run pages on: what passes on these passes on larger ones.
    private static readonly int[] SmallStacks = [1024, 1536];

    public static TheoryData<string, int, int, int> Recursions()
    {
        var data = new TheoryData<string, int, int, int>();
        foreach (int stack in Stacks)
        {
            data.Add("cheap", 1, 997, stack);
            data.Add("cheap", 1, 9000, stack);
            data.Add("innerText", 200, 997, stack);
            data.Add("svgBox", 200, 997, stack);
            data.Add("computedStyle", 200, 997, stack);
            data.Add("layout", 200, 997, stack);
            data.Add("innerHTML", 200, 997, stack);
            data.Add("clone", 200, 997, stack);
            data.Add("event", 1, 997, stack);
            data.Add("customElement", 1, 997, stack);
            data.Add("mutationObserver", 200, 997, stack);
        }
        return data;
    }

    public static TheoryData<string, int> Reentries()
    {
        var data = new TheoryData<string, int>();
        foreach (int stack in Stacks)
        {
            data.Add("redispatch", stack);
            data.Add("connectedCallback", stack);
            data.Add("attributeChangedCallback", stack);
        }
        return data;
    }

    public static TheoryData<string, int> Conversions()
    {
        var data = new TheoryData<string, int>();
        foreach (int stack in Stacks)
        {
            foreach (string operation in new[] { "cheap", "innerText", "svgBox", "computedStyle" })
            {
                data.Add(operation, stack);
            }
        }
        return data;
    }

    public static TheoryData<string, int> DeepContent()
    {
        var data = new TheoryData<string, int>();
        foreach (int stack in SmallStacks)
        {
            data.Add("innerText", stack);
            data.Add("svgBox", stack);
            data.Add("computedStyle", stack);
            data.Add("rangeClone", stack);
            data.Add("rangeExtract", stack);
            data.Add("deepClone", stack);
            data.Add("typedVar", stack);
            data.Add("typedBlocks", stack);
            data.Add("typedSerialize", stack);
            data.Add("typedMath", stack);
        }
        return data;
    }

    private static async Task InChildAsync(string drive, string operation, int nesting, int depth, int stackKilobytes)
    {
        string self = Environment.ProcessPath!;
        var start = new ProcessStartInfo(self) { RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(typeof(StackDepthTests).Assembly.Location);
        }
        foreach (string argument in new[] { "-explicit", "only", "-method", typeof(StackDepthTests).FullName + "." + nameof(Child) })
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment[Variable] = string.Join(',', drive, operation, nesting, depth, stackKilobytes);
        start.Environment["DOTNET_DbgEnableMiniDump"] = "0";

        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        string all = await output + await error;
        // A stack trace of an overflow is thousands of lines; its first ones name the walk.
        Assert.True(process.ExitCode == 0, "exit " + process.ExitCode.ToString(CultureInfo.InvariantCulture) + ": " + all[..Math.Min(all.Length, 3000)]);
    }

    /// <summary>The child process's side: does nothing unless a test above started it.</summary>
    [Fact(Explicit = true)]
    public void Child()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { } spec)
        {
            return;
        }
        string[] parts = spec.Split(',');
        string title = "";
        int stackKilobytes = int.Parse(parts[4], CultureInfo.InvariantCulture);
        var thread = new Thread(
            () =>
            {
                if (parts[0] != "entry")
                {
                    title = Run(parts[0], parts[1], parts[2], parts[3]);
                    return;
                }
                // Each frame below holds 4 KB and a little more, so this many leave about the stack asked for.
                int left = int.Parse(parts[3], CultureInfo.InvariantCulture);
                Deep((stackKilobytes - left) / 5, () => title = Run("toString", parts[1], parts[2], "100"));
            },
            stackKilobytes * 1024);
        thread.Start();
        thread.Join();
        // Anything else means the page never got as far as the call under test.
        Assert.True(title is "done" or "RangeError", "the page ended with: " + title);
    }

    private static int Deep(int frames, Action then)
    {
        Span<byte> used = stackalloc byte[4096];
        used.Fill((byte)frames);
        if (frames <= 0)
        {
            then();
            return 0;
        }
        return Deep(frames - 1, then) + used[frames % used.Length];
    }

    private static string Run(string drive, string operation, string nesting, string depth)
    {
        string script = drive == "reading" ? ReadingScript(nesting, depth) : "var CASE='" + operation + "', DRIVE='" + drive + "', N=" + nesting + ", DEPTH=" + depth + ";\n" + Script();
        var files = new MapResolver().Add("/index.html", "<!doctype html><title>-</title><body><div id=h></div><script>" + script + "</script></body>");
        using var page = HeadlessPage.Load(
            new Uri(Pages.Root, "index.html"),
            new HeadlessOptions { Resolver = files, ScriptTimeout = TimeSpan.FromMinutes(3) });
        page.RunUntilIdle(1000);
        string title = page.DomDocument.Title;
        return title == "-" ? string.Join("; ", page.UncaughtErrors.Select(e => e.Message)) : title;
    }

    // The function is compiled by many shallow calls before the deep one.
    private static string ReadingScript(string nesting, string depth)
    {
        string[] locals = [.. Enumerable.Range(0, 100).Select(i => "a" + i.ToString(CultureInfo.InvariantCulture))];
        return "var h = document.getElementById('h'), leaf = h, on = false, end = 20; for (var i = 1; i < " + nesting + "; i++) leaf = leaf.appendChild(document.createElement('div')); leaf.textContent = 'x';\n"
            + "function f(n) { var " + string.Join(',', locals.Select(a => a + "=n")) + "; if (on) h.innerText; if (n >= end) return 0; const x = f(n + 1); return x + " + string.Join('+', locals) + "; }\n"
            + "for (var i = 0; i < 2000; i++) f(0);\non = true; end = " + depth + "; try { f(0); document.title = 'done'; } catch (e) { document.title = e.name === 'RangeError' ? 'RangeError' : e.name + ': ' + e.message; }";
    }

    private static string Script()
    {
        // Three hundred locals make the frame of the compiled function large.
        string[] locals = [.. Enumerable.Range(0, 300).Select(i => "a" + i.ToString(CultureInfo.InvariantCulture))];
        var recurse = new StringBuilder("function recurse(n) { var ")
            .AppendJoin(',', locals.Select(a => a + "=n"))
            .Append("; hit(); if (n <= 0) return 0; const x = recurse(n - 1); hit(); return x + ")
            .AppendJoin('+', locals)
            .Append("; }\n");
        return recurse + """
            var h = document.getElementById('h'), leaf, tree, flip = 0, count = 0, quiet = false;
            function nest(n, parent) { for (var i = 0; i < n; i++) parent = parent.appendChild(document.createElement('div')); return parent; }
            function attached() { leaf = nest(N, h); leaf.textContent = 'x'; tree = h.firstChild; }
            function dirty() { flip ^= 1; leaf.style.width = flip ? '10px' : '11px'; }
            var cases = {
              cheap: [attached, function () { h.getAttribute('id'); }],
              innerText: [attached, function () { dirty(); h.innerText; }],
              svgBox: [function () {
                  var ns = 'http://www.w3.org/2000/svg', c = tree = document.createElementNS(ns, 'svg');
                  for (var i = 0; i < N; i++) c = c.appendChild(document.createElementNS(ns, 'g'));
                  h.appendChild(tree); leaf = c;
                }, function () { leaf.setAttribute('id', 'i' + (flip ^= 1)); tree.getBBox(); tree.getBoundingClientRect(); }],
              computedStyle: [attached, function () { dirty(); getComputedStyle(leaf).color; }],
              layout: [attached, function () { dirty(); leaf.getBoundingClientRect(); }],
              innerHTML: [attached, function () { h.firstChild.innerHTML = '<div>'.repeat(N) + 'x'; }],
              clone: [attached, function () { tree.cloneNode(true); }],
              rangeClone: [function () { tree = document.createElement('div'); leaf = nest(N, tree); },
                function () { var r = document.createRange(); r.setStart(tree, 0); r.setEnd(leaf, 0); r.cloneContents(); }],
              rangeExtract: [function () { tree = document.createElement('div'); leaf = nest(N, tree); leaf.textContent = 'x'; },
                function () { var r = document.createRange(); r.setStart(tree, 0); r.setEnd(leaf, 0); r.extractContents(); }],
              deepClone: [function () { attached(); }, function () {
                  tree.cloneNode(true);
                  var o = 1; for (var i = 0; i < N; i++) o = [o];
                  try { structuredClone(o); } catch (e) { if (e.name !== 'DataCloneError') throw e; }
                }],
              typedVar: [function () {}, function () {
                  String(CSSStyleValue.parse('--x', 'var(--a,'.repeat(N) + 'x' + ')'.repeat(N)));
                  CSSStyleValue.parseAll('--x', 'var(--a,'.repeat(N) + 'x' + ')'.repeat(N));
                }],
              typedBlocks: [function () {}, function () {
                  String(CSSStyleValue.parse('--x', '('.repeat(N) + 'x' + ')'.repeat(N)));
                  h.style.setProperty('--y', 'f('.repeat(N) + ')'.repeat(N));
                  h.attributeStyleMap.get('--y');
                }],
              typedSerialize: [function () {}, function () {
                  var u = new CSSUnparsedValue(['x']);
                  for (var i = 0; i < N; i++) u = new CSSUnparsedValue([new CSSVariableReferenceValue('--a', u)]);
                  String(u);
                }],
              typedMath: [function () {}, function () {
                  function deep() {
                    var v = CSS.px(1);
                    for (var i = 0; i < N; i++) v = i % 2 ? new CSSMathSum(v, CSS.px(1)) : new CSSMathNegate(new CSSMathMin(v));
                    return v;
                  }
                  var a = deep(); String(a); a.equals(deep()); a.to('px'); a.toSum(); a.type();
                }],
              event: [function () { h.addEventListener('x', function () { h.id; }); }, function () { h.dispatchEvent(new Event('x')); }],
              customElement: [function () { customElements.define('x-c', class extends HTMLElement { connectedCallback() { this.id; } }); },
                function () { h.appendChild(document.createElement('x-c')).remove(); }],
              mutationObserver: [function () { attached(); new MutationObserver(function () { tree.cloneNode(true); }).observe(tree, { subtree: true, attributes: true }); },
                function () { leaf.setAttribute('a', '1'); }],
              redispatch: [function () { h.addEventListener('y', function () { if (++count < N) h.dispatchEvent(new Event('y')); }); },
                function () { h.dispatchEvent(new Event('y')); }],
              connectedCallback: [function () {
                  customElements.define('x-a', class extends HTMLElement { connectedCallback() { if (++count < N) this.appendChild(document.createElement('x-a')); } });
                }, function () { h.appendChild(document.createElement('x-a')); }],
              attributeChangedCallback: [function () {
                  customElements.define('x-b', class extends HTMLElement {
                    static observedAttributes = ['v'];
                    attributeChangedCallback(a, o, v) { if (+v < N) this.setAttribute('v', +v + 1); }
                  });
                }, function () { document.createElement('x-b').setAttribute('v', '0'); }],
            };
            function hit() { if (!quiet) cases[CASE][1](); }
            try {
              cases[CASE][0]();
              if (DRIVE === 'recursion') {
                // Enough shallow calls for the engine to compile the function.
                quiet = true; for (var i = 0; i < 800; i++) recurse(20); quiet = false;
                recurse(DEPTH);
              } else if (DRIVE === 'frame') {
                var frame = h.appendChild(document.createElement('iframe'));
                frame.setAttribute('sandbox', 'allow-scripts');
                frame.srcdoc = '<p>x</p><script>onunload = function () { (function r() { document.body.innerText; r(); })(); };</' + 'script>';
                frame.onload = function () {
                  try {
                    (function convert(n) { if (n > 0) `${{ toString() { convert(n - 1); return ''; } }}`; else frame.remove(); })(DEPTH);
                    document.title = 'done';
                  } catch (e) { document.title = e.name === 'RangeError' ? 'RangeError' : e.name + ': ' + e.message; }
                };
              } else if (DRIVE === 'toString') {
                // The engine ends a script that re-enters it more than 120 levels deep, so stay below that.
                (function convert(n) { hit(); if (n > 0) `${{ toString() { convert(n - 1); return ''; } }}`; })(DEPTH);
              } else {
                cases[CASE][1]();
              }
              if (DRIVE !== 'frame') document.title = 'done';
            } catch (e) { document.title = e.name === 'RangeError' ? 'RangeError' : e.name + ': ' + e.message; }
            """;
    }
}
