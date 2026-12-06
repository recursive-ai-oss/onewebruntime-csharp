using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Fuzz;

/// <summary>
/// The binding target: every input is a program of member accesses, calls and assignments on the DOM objects of one real document, with
/// arguments drawn from a pool of hostile script values (wrong types, huge numbers, symbols, cyclic and throwing objects, detached nodes).
/// A script error is the expected answer; a .NET exception of an internal kind that reaches script means the bindings or the behaviour
/// let a bad value through, and the target throws.
/// </summary>
internal sealed class BindingModel
{
    // The host's thread: posted work waits until the script that posted it has returned, as on a real event loop.
    private sealed class QueueContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback, object?)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

        public void Drain()
        {
            for (int guard = 0; _queue.Count > 0 && guard < 10000; guard++)
            {
                var (d, state) = _queue.Dequeue();
                d(state);
            }
        }
    }

    private static readonly string[] s_internalKinds =
    [
        "NullReferenceException", "InvalidCastException", "IndexOutOfRangeException", "KeyNotFoundException", "ArgumentOutOfRangeException",
        "OverflowException", "InvalidOperationException", "NotSupportedException", "FormatException", "DivideByZeroException",
        "StackOverflow", "OutOfMemoryException", "ArrayTypeMismatchException", "NullReference",
    ];

    private ScriptingContext _context;
    private readonly QueueContext _queue = new();
    private int _runs;

    public BindingModel() => _context = Create();

    private ScriptingContext Create()
    {
        var document = MutableDocument.Parse("<div id=a class='x y'><p id=b>text</p><input id=c></div>");
        // Page realms are unbounded by default; this target keeps the engine's 2 GiB bound on purpose, so an input that allocates without
        // limit ends in a limit report instead of exhausting the machine. Many small inputs also add up to it (it is a total over the realm's
        // life), which the runner handles by starting a new realm and replaying the input there.
        var context = new ScriptingContext(new WebHost { SynchronizationContext = _queue, ScriptLimits = new EngineLimits { MaxAllocatedBytes = 2L << 30 } }, new Uri("https://example.test/"), document);
        context.Engine.Evaluate(Prelude);
        _queue.Drain();
        return context;
    }

    private const string Prelude = """
        globalThis.pool = [
          undefined, null, true, false, 0, -1, 1.5, NaN, Infinity, 2 ** 53, -(2 ** 31) - 1, 2 ** 32, 'x'.repeat(100000), '', 'a b', '<b>x</b>', '\u0000', '\ud800', 'data-',
          Symbol('s'), 10n, [], [1, 2, 3], {}, { toString() { throw new Error('x'); } }, { valueOf() { return NaN; } },
          function () {}, () => 1, new Proxy({}, {}), Object.create(null),
          document, document.body, document.getElementById('a'), document.getElementById('b'), document.createElement('x-y'),
          document.createTextNode('t'), document.createDocumentFragment(), document.createComment('c'), new Event('e'), new CustomEvent('c', { detail: 1 }),
          (() => { const o = {}; o.self = o; return o; })(), { length: 2 ** 32 }, { length: -1 }, Object.freeze([1]), new Array(1e5),
        ];
        globalThis.targets = () => [document, document.documentElement, document.body, document.getElementById('a'), document.getElementById('b'), document.getElementById('c'),
          document.createElement('x-y'), document.createTextNode('t'), document.createDocumentFragment(), document.createRange(), new Event('e'), new EventTarget(), new AbortController(),
          document.getElementById('a').classList, document.getElementById('a').attributes, document.getElementById('a').children, document.getElementById('a').dataset];
        globalThis.keysOf = o => { const out = []; for (let p = o; p && p !== Object.prototype; p = Object.getPrototypeOf(p)) { for (const k of Object.getOwnPropertyNames(p)) { if (k !== 'constructor') { out.push(k); } } } return out; };
        globalThis.step = (op, ti, ki, a, b, c) => {
          const ts = targets(); const t = ts[ti % ts.length]; const keys = keysOf(t); if (keys.length === 0) { return ''; }
          const k = keys[ki % keys.length]; const args = [pool[a % pool.length], pool[b % pool.length], pool[c % pool.length]];
          try {
            if (op % 3 === 0) { const f = t[k]; if (typeof f === 'function') { f.apply(t, args.slice(0, op % 4)); } }
            else if (op % 3 === 1) { t[k] = args[0]; }
            else { void t[k]; }
          } catch (e) { return String(e && e.name) + ':' + String(e && e.message).slice(0, 80); }
          return '';
        };
        """;

    public void Execute(byte[] data)
    {
        if (++_runs % 2000 == 0)
        {
            // The document accumulates changes; restart the tree now and then so the state stays small. An earlier input may have removed the
            // fixture element (the program is free to remove, replace or detach any node), and a page would see the same null from
            // getElementById, so the model starts a new page instead of treating its own reset as a finding.
            bool restarted = false;
            try
            {
                restarted = _context.Engine.ToDisplayString(_context.Engine.Evaluate("(() => { const a = document.getElementById('a'); if (a === null) { return false; } a.replaceChildren(); return true; })()")) != "true";
                _queue.Drain();
            }
            catch (JsException)
            {
                restarted = true;
            }

            if (restarted)
            {
                _context = Create();
            }
        }
        var program = new StringBuilder("const r = [];\n");
        for (int i = 0; i + 5 < data.Length && i < 120; i += 6)
        {
            program.Append("r.push(step(").Append(data[i]).Append(',').Append(data[i + 1]).Append(',').Append(data[i + 2] | (data[i + 3] << 8)).Append(',').Append(data[i + 4]).Append(',').Append(data[i + 5]).Append(',').Append(i % 7).Append("));\n");
        }
        program.Append("r.join('\\n')");
        string result;
        try
        {
            result = _context.Engine.ToDisplayString(_context.Engine.Evaluate(program.ToString()));
            _queue.Drain();
        }
        catch (JsException)
        {
            return; // a script error that escaped the program's own handlers (stack depth, memory limit) is a script outcome
        }
        foreach (string line in result.Split('\n'))
        {
            foreach (string kind in s_internalKinds)
            {
                if (line.Contains(kind, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("internal error reached script: " + line);
                }
            }
        }
    }
}
