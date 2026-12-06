using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Fuzz;

/// <summary>
/// The module-loader target: every input is a random module graph served by an in-memory resolver (JavaScript, JSON and CSS modules, static
/// and dynamic imports, cycles, top-level await, import maps with scopes and trailing-slash keys, failing and delayed fetches, wrong MIME
/// types, syntax errors, bad specifiers, wrong or missing <c>type</c> attributes), started through one of three entry points: the host's
/// module import, a <c>&lt;script type=module&gt;</c> element, or <c>import()</c> from a classic script.
/// <para>The model knows from the generator what the graph should do (HTML §8.1.5 "fetch a module script graph", ECMA-262 §16.2.1.5
/// module records), so it checks:</para>
/// <list type="bullet">
/// <item>the loop reaches quiescence and the entry settles: no hang, no lost completion;</item>
/// <item>no .NET exception leaves the engine;</item>
/// <item>every module's body runs at most once, however many imports and cycles reach it;</item>
/// <item>when a fetch, parse, MIME, resolution or attribute failure sits in the static graph, nothing in the graph evaluates and the entry
/// rejects (or the element fires <c>error</c>, never <c>load</c>);</item>
/// <item>when nothing in the static graph can fail, the entry succeeds and every module of it ran exactly once;</item>
/// <item>when only an evaluation can fail (a throw), the entry rejects and does not fire <c>load</c>.</item>
/// </list>
/// </summary>
internal sealed class ModuleModel
{
    private const int MaxModules = 7;
    private static readonly Uri Origin = new("https://m.test/");

    private enum Kind { Js, Json, Css }

    private enum Fate { Ok, NotFound, ResolverFails, Syntax, WrongMime, Throws, Delayed }

    private sealed class Edge
    {
        public int Target;
        public bool Bad;

        /// <summary>True when the failure is of the kind that is not a network failure: a bad specifier or type attribute.</summary>
        public bool NotNetwork;
        public string Specifier = "";
        public string Attribute = "";
    }

    private sealed class Mod
    {
        public Kind Kind;
        public bool InScope;
        public Fate Fate;
        public bool NoContentType;
        public string Body = "";
        public readonly List<Edge> Static = [];
    }

    private sealed class Resolver : IResourceResolver
    {
        public readonly Dictionary<string, (string Body, string Type, int Status, bool Fail, TaskCompletionSource? Gate)> Files = [];

        public async ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, System.Threading.CancellationToken cancellationToken)
        {
            if (!Files.TryGetValue(request.Url.AbsoluteUri, out var file))
            {
                throw new ResourceResolverException("no such file: " + request.Url);
            }

            if (file.Gate is { } gate)
            {
                await gate.Task;
            }

            if (file.Fail)
            {
                throw new ResourceResolverException("the network failed: " + request.Url);
            }

            var headers = new List<KeyValuePair<string, string>>();
            if (file.Type.Length > 0)
            {
                headers.Add(new KeyValuePair<string, string>("Content-Type", file.Type));
            }

            return new ResourceResponse(file.Status, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(file.Body))) { Headers = headers, FinalUrl = request.Url };
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, System.Threading.CancellationToken cancellationToken) =>
            ValueTask.FromException<IWebSocketChannel>(new ResourceResolverException("no sockets"));
    }

    private readonly byte[] _data;
    private int _pos;
    private readonly List<Mod> _mods = [];
    private readonly List<TaskCompletionSource> _gates = [];
    private readonly Resolver _resolver = new();
    private readonly ManualClock _clock = new(DateTimeOffset.UnixEpoch);
    private readonly ManualSynchronizationContext _host = new();
    private readonly int[] _evaluated = new int[MaxModules];
    private readonly List<string> _outcomes = [];
    private bool _mapped;

    public ModuleModel(byte[] data) => _data = data;

    /// <summary>The target: any bytes describe a graph; a broken invariant throws.</summary>
    internal static void Run(ReadOnlySpan<byte> data) => new ModuleModel(data.Length > 2048 ? data[..2048].ToArray() : data.ToArray()).Execute();

    private byte Next() => _pos < _data.Length ? _data[_pos++] : (byte)0;

    private static string Name(int index, Mod m) => "m" + index + (m.Kind switch { Kind.Json => ".json", Kind.Css => ".css", _ => ".js" });

    private static string PathOf(int index, Mod m) => (m.InScope ? "/s/" : "/") + Name(index, m);

    private static string UrlOf(int index, Mod m) => "https://m.test" + PathOf(index, m);

    public void Execute()
    {
        int count = 2 + (Next() % (MaxModules - 1));
        _mapped = Next() % 5 != 0;
        for (int i = 0; i < count; i++)
        {
            byte kindByte = Next();
            _mods.Add(new Mod
            {
                // Module 0 is the entry and stays JavaScript so every entry point can name it.
                Kind = i == 0 ? Kind.Js : (kindByte % 10) switch { < 7 => Kind.Js, < 9 => Kind.Json, _ => Kind.Css },
                InScope = Next() % 4 == 0,
                Fate = (Next() % 16) switch { < 10 => Fate.Ok, 10 => Fate.NotFound, 11 => Fate.ResolverFails, 12 => Fate.Syntax, 13 => Fate.WrongMime, 14 => Fate.Throws, _ => Fate.Delayed },
                NoContentType = Next() % 6 == 0,
            });
        }

        for (int i = 0; i < count; i++)
        {
            Build(i, count);
        }

        foreach (Mod m in _mods)
        {
            // WrongMime applies to JavaScript and JSON; a CSS module just stays what it is.
            if (m.Kind == Kind.Css && m.Fate is Fate.WrongMime or Fate.Syntax)
            {
                m.Fate = Fate.Ok;
            }

            if (m.Kind != Kind.Js && m.Fate == Fate.Throws)
            {
                m.Fate = Fate.Ok;
            }
        }

        for (int i = 0; i < count; i++)
        {
            Serve(i);
        }

        int mode = Next() % 3;
        bool withDocument = mode == 1 || Next() % 2 == 0;
        var host = new WebHost
        {
            Clock = _clock,
            Scheduler = _clock,
            SynchronizationContext = _host,
            Console = new RecordingConsole(),
            Resolver = _resolver,
            ScriptTimeout = TimeSpan.FromSeconds(5),
        };
        MutableDocument? document = withDocument ? MutableDocument.Parse("<html><head></head><body></body></html>") : null;
        var page = new ScriptingContext(host, new Uri("https://m.test/index.html"), document);
        JsRealm js = page.Realm.Js;
        js.DefineData(js.Global, "evaluated", JsValue.FromObject(js.NewFunction("evaluated", 1, (_, a) =>
        {
            int index = (int)js.ToNumber(a[0]);
            if (index >= 0 && index < _evaluated.Length)
            {
                _evaluated[index]++;
            }

            return JsValue.Undefined;
        })), JsAttributes.Method);
        js.DefineData(js.Global, "outcome", JsValue.FromObject(js.NewFunction("outcome", 1, (_, a) =>
        {
            _outcomes.Add(js.ToDisplayString(a[0]));
            return JsValue.Undefined;
        })), JsAttributes.Method);
        if (_mapped)
        {
            page.Modules.RegisterImportMap(ImportMapJson(), Origin);
        }

        Task<JsValue>? entry = null;
        string entryUrl = UrlOf(0, _mods[0]);
        switch (mode)
        {
            case 0:
                entry = page.ImportModuleAsync(new Uri(entryUrl));
                break;
            case 1:
                page.RunClassicScript(
                    "const s = document.createElement('script'); s.type = 'module'; s.src = '" + entryUrl + "';" +
                    "s.addEventListener('load', () => outcome('load')); s.addEventListener('error', () => outcome('error'));" +
                    "document.documentElement.append(s);",
                    "fuzz-entry");
                break;
            default:
                page.RunClassicScript("import('" + entryUrl + "').then(() => outcome('ok'), () => outcome('err'));", "fuzz-entry");
                break;
        }

        try
        {
            Pump(page);
            Verify(mode, entry);
        }
        catch (InvariantException e)
        {
            throw new InvariantException(e.Message + "\n" + Describe(mode), e);
        }
    }

    /// <summary>The graph in words, so a crash report can be read without a debugger.</summary>
    private string Describe(int mode)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("entry mode ").Append(mode).Append(", import map ").Append(_mapped ? "yes" : "no").Append(", outcomes [").Append(string.Join(",", _outcomes)).Append("]\n");
        for (int i = 0; i < _mods.Count; i++)
        {
            Mod m = _mods[i];
            sb.Append(UrlOf(i, m)).Append(" fate=").Append(m.Fate).Append(" noType=").Append(m.NoContentType).Append(" ran=").Append(_evaluated[i]).Append('\n').Append(m.Body).Append('\n');
        }

        return sb.ToString();
    }

    private void Build(int index, int count)
    {
        Mod m = _mods[index];
        var body = new System.Text.StringBuilder();
        if (m.Kind == Kind.Js)
        {
            int edges = Next() % 4;
            for (int e = 0; e < edges; e++)
            {
                Edge edge = MakeEdge(index, count);
                m.Static.Add(edge);
                body.Append("import " + Quote(edge.Specifier) + edge.Attribute + ";\n");
            }

            body.Append("evaluated(" + index + ");\n");
            if (Next() % 3 == 0)
            {
                int dynamicTarget = Next() % count;
                Mod t = _mods[dynamicTarget];
                string spec = Next() % 2 == 0 ? UrlOf(dynamicTarget, t) : "nope-" + dynamicTarget;
                string with = t.Kind switch { Kind.Json => ", { with: { type: 'json' } }", Kind.Css => ", { with: { type: 'css' } }", _ => "" };
                body.Append("import(" + Quote(spec) + with + ").catch(() => {});\n");
            }

            switch (Next() % 6)
            {
                case 0:
                    body.Append("await Promise.resolve();\n");
                    break;
                case 1:
                    body.Append("await new Promise(r => setTimeout(r, " + (Next() % 50) + "));\n");
                    break;
                // (A top-level await on an import of a module still waiting on this one is a genuine deadlock, so it is not generated.)
                default:
                    break;
            }

            if (m.Fate == Fate.Throws)
            {
                body.Append("throw new Error('module " + index + " throws');\n");
            }

            if (m.Fate == Fate.Syntax)
            {
                body.Append("let = = ;\n");
            }
        }
        else if (m.Kind == Kind.Json)
        {
            body.Append(m.Fate == Fate.Syntax ? "{ not json" : "{ \"index\": " + index + ", \"list\": [1, 2, 3] }");
        }
        else
        {
            body.Append(".m" + index + " { color: red; }");
        }

        m.Body = body.ToString();
    }

    private Edge MakeEdge(int from, int count)
    {
        int target = Next() % count;
        Mod t = _mods[target];
        Mod importer = _mods[from];
        var edge = new Edge { Target = target };
        string path = PathOf(target, t);
        switch (Next() % 9)
        {
            case 0:
                edge.Specifier = path;
                break;
            case 1:
                edge.Specifier = UrlOf(target, t);
                break;
            case 2:
                // Relative to the importer's directory.
                edge.Specifier = importer.InScope == t.InScope ? "./" + Name(target, t) : t.InScope ? "./s/" + Name(target, t) : "../" + Name(target, t);
                break;
            case 3:
                edge.Specifier = "b" + target;
                edge.Bad = !_mapped;
                break;
            case 4:
                edge.Specifier = "lib" + path;
                edge.Bad = !_mapped;
                break;
            case 5:
                // The scoped mapping: modules under /s/ see a different "dep" than the rest.
                edge.Specifier = "dep";
                edge.Target = importer.InScope ? 1 % count : 0;
                t = _mods[edge.Target];
                edge.Bad = !_mapped;
                break;
            case 6:
                edge.Specifier = new[] { "nope", "", "http://[bad", "./", "x:y", "../../../..//q.js" }[Next() % 6];
                edge.Bad = true;
                edge.NotNetwork = true;
                break;
            default:
                edge.Specifier = path;
                break;
        }

        string wanted = t.Kind switch { Kind.Json => " with { type: 'json' }", Kind.Css => " with { type: 'css' }", _ => "" };
        // One import in eight leaves the attribute off or puts the wrong one on: a module of the wrong type must fail, not load.
        if (Next() % 8 == 0)
        {
            edge.Attribute = wanted.Length == 0 ? " with { type: 'json' }" : "";
            edge.Bad = true;
            edge.NotNetwork = true;
        }
        else
        {
            edge.Attribute = wanted;
        }

        edge.NotNetwork = edge.Bad;
        return edge;
    }

    private static string Quote(string s) => "'" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "'";

    private string ImportMapJson()
    {
        var sb = new System.Text.StringBuilder("{\"imports\":{");
        for (int i = 0; i < _mods.Count; i++)
        {
            sb.Append("\"b" + i + "\":\"" + UrlOf(i, _mods[i]) + "\",");
        }

        sb.Append("\"lib/\":\"/\",\"dep\":\"" + UrlOf(0, _mods[0]) + "\"},");
        sb.Append("\"scopes\":{\"/s/\":{\"dep\":\"" + UrlOf(1, _mods[1]) + "\"}}}");
        return sb.ToString();
    }

    private void Serve(int index)
    {
        Mod m = _mods[index];
        string type = m.Kind switch { Kind.Json => "application/json", Kind.Css => "text/css", _ => "text/javascript" };
        if (m.Fate == Fate.WrongMime)
        {
            type = "text/plain";
        }
        else if (m.NoContentType)
        {
            type = "";
        }

        TaskCompletionSource? gate = null;
        if (m.Fate == Fate.Delayed)
        {
            gate = new TaskCompletionSource();
            _gates.Add(gate);
        }

        _resolver.Files[UrlOf(index, m)] = (m.Body, type, m.Fate == Fate.NotFound ? 404 : 200, m.Fate == Fate.ResolverFails, gate);
    }

    private void Pump(ScriptingContext page)
    {
        // Fetch completions hop through the thread pool before they are posted back to the host, so a quiet host is not yet a finished graph:
        // wait (up to about ten seconds) while the loader still has requests in flight.
        for (int round = 0; round < 10_000; round++)
        {
            _host.RunUntilEmpty(100_000);
            // Delayed fetches finish in an order the input chooses, between host steps.
            if (_gates.Count > 0)
            {
                int pick = Next() % _gates.Count;
                _gates[pick].TrySetResult();
                _gates.RemoveAt(pick);
                continue;
            }

            if (!page.Modules.IsQuiescent)
            {
                System.Threading.Thread.Sleep(1);
                continue;
            }

            _clock.RunFrame();
            _clock.Advance(TimeSpan.FromSeconds(1));
            if (_host.Pending == 0 && page.Loop.PendingTasks == 0 && page.Timers.ActiveCount == 0 && page.Frames.PendingCount == 0 && page.Modules.IsQuiescent)
            {
                return;
            }
        }

        throw new InvariantException("the event loop did not go quiet: a module graph hangs (host " + _host.Pending + ", tasks " + page.Loop.PendingTasks + ", timers " + page.Timers.ActiveCount + ", frames " + page.Frames.PendingCount + ", loader quiet " + page.Modules.IsQuiescent + ")");
    }

    private void Verify(int mode, Task<JsValue>? entry)
    {
        for (int i = 0; i < _mods.Count; i++)
        {
            if (_evaluated[i] > 1)
            {
                throw new InvariantException("module " + i + " evaluated " + _evaluated[i] + " times");
            }
        }

        // Walk the static graph from the entry. Cycles end at modules already seen.
        var seen = new HashSet<int>();
        bool fetchFailure = false;
        bool networkOnly = true;
        bool evaluationFailure = false;
        var stack = new Stack<int>();
        stack.Push(0);
        seen.Add(0);
        while (stack.Count > 0)
        {
            int i = stack.Pop();
            Mod m = _mods[i];
            if (m.Fate is Fate.NotFound or Fate.ResolverFails or Fate.Syntax or Fate.WrongMime)
            {
                fetchFailure = true;
                // HTML "fetch a single module script": a network error or a wrong MIME type gives a null script (the element fires error);
                // a parse error, bad specifier or bad type attribute gives a script with an error to rethrow (reported, no event).
                networkOnly &= m.Fate != Fate.Syntax;
            }

            if (m.Fate == Fate.Throws)
            {
                evaluationFailure = true;
            }

            foreach (Edge e in m.Static)
            {
                if (e.Bad)
                {
                    fetchFailure = true;
                    networkOnly &= !e.NotNetwork;
                    continue;
                }

                if (seen.Add(e.Target))
                {
                    stack.Push(e.Target);
                }
            }
        }

        bool succeeded;
        switch (mode)
        {
            case 0:
                if (entry is null || !entry.IsCompleted)
                {
                    throw new InvariantException("the module import never settled");
                }

                succeeded = !entry.IsFaulted && !entry.IsCanceled;
                _ = entry.Exception;
                break;
            case 1:
                bool load = _outcomes.Contains("load");
                bool error = _outcomes.Contains("error");
                if (load && error)
                {
                    throw new InvariantException("the script element fired both load and error");
                }

                if (_outcomes.Count > 1)
                {
                    throw new InvariantException("the script element fired more than one event: " + string.Join(",", _outcomes));
                }

                if (fetchFailure && networkOnly && !error)
                {
                    throw new InvariantException("a graph with a fetch failure fired no error event: [" + string.Join(",", _outcomes) + "]");
                }

                if (fetchFailure && load)
                {
                    throw new InvariantException("a graph with a failure fired load");
                }

                if (!fetchFailure && !evaluationFailure && !load)
                {
                    throw new InvariantException("a healthy graph fired no load event: [" + string.Join(",", _outcomes) + "]");
                }

                succeeded = load;
                break;
            default:
                if (_outcomes.Count != 1)
                {
                    throw new InvariantException("import() settled " + _outcomes.Count + " times");
                }

                succeeded = _outcomes[0] == "ok";
                break;
        }

        if (fetchFailure)
        {
            if (succeeded)
            {
                throw new InvariantException("a graph with a fetch, parse, MIME, resolution or attribute failure was loaded");
            }

            for (int i = 0; i < _mods.Count; i++)
            {
                if (_evaluated[i] != 0)
                {
                    throw new InvariantException("module " + i + " ran although its graph failed to load");
                }
            }

            return;
        }

        if (evaluationFailure)
        {
            if (succeeded)
            {
                throw new InvariantException("a graph with a throwing module was reported as evaluated");
            }

            return;
        }

        if (!succeeded)
        {
            throw new InvariantException("a healthy graph was rejected");
        }

        foreach (int i in seen)
        {
            if (_mods[i].Kind == Kind.Js && _evaluated[i] != 1)
            {
                throw new InvariantException("module " + i + " is in the loaded graph and ran " + _evaluated[i] + " times");
            }
        }
    }

    /// <summary>Seed inputs for the mutator: short byte strings that already produce small graphs.</summary>
    internal static string[] Seeds { get; } =
    [
        "\u0003\u0001\u0000\u0000\u0000\u0000\u0000\u0000\u0001\u0000\u0000\u0000\u0000\u0000",
        "\u0004\u0001\u0002\u0003\u0004\u0005\u0006\u0007\u0008\u0009\u000a\u000b\u000c\u000d\u000e\u000f",
        "\u0005\u0000\u0000\u0000\u0000\u0000\u0001\u0000\u0000\u0000\u0000\u0002\u0000\u0000\u0000\u0000\u0003\u0000\u0000\u0000",
        "\u0002\u0001\u0008\u0000\u000e\u0000\u0000\u0000\u0001\u0001\u0002\u0003\u0004",
    ];
}
