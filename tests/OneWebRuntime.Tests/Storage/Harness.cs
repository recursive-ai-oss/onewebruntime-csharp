using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.IndexedDb.Engine;

namespace RecursiveAI.OneWebRuntime.Tests.Storage;

/// <summary>
/// A deterministic event loop: tasks run in the order they were queued, a microtask checkpoint and the commit participants run after
/// each task, and nothing runs until the test says so.
/// </summary>
internal sealed class StubLoop : IEventLoop, IMicrotasks
{
    private readonly Queue<Action> _tasks = new();
    private readonly Queue<Action> _micro = new();
    private readonly List<ICommitParticipant> _participants = [];

    public SynchronizationContext Context { get; } = new();

    public IMicrotasks Microtasks => this;

    public bool IsRunningTask { get; private set; }

    public bool IsEmpty => _micro.Count == 0;

    public bool IsPerformingCheckpoint { get; private set; }

    public int QueuedTasks => _tasks.Count;

    public void QueueTask(TaskSource source, Action steps) => _tasks.Enqueue(steps);

    public void QueueMicrotask(Action steps) => _micro.Enqueue(steps);

    public List<ErrorReport> Reported { get; } = new();

    public void ReportException(ErrorReport report) => Reported.Add(report);

    public void Enqueue(Action steps) => _micro.Enqueue(steps);

    public void AddCommitParticipant(ICommitParticipant participant) => _participants.Add(participant);

    public void AddRenderingStep(IRenderingStep renderingStep)
    {
    }

    public void RenderingOpportunity(double timestamp)
    {
    }

    public Task RunUntilIdleAsync(CancellationToken cancellationToken = default)
    {
        RunUntilIdle();
        return Task.CompletedTask;
    }

    public void PerformCheckpoint()
    {
        if (IsPerformingCheckpoint)
        {
            return;
        }
        IsPerformingCheckpoint = true;
        try
        {
            while (_micro.Count > 0)
            {
                _micro.Dequeue()();
            }
        }
        finally
        {
            IsPerformingCheckpoint = false;
        }
    }

    /// <summary>Runs one task, then the microtask checkpoint and the commit participants, as the loop does.</summary>
    public bool RunOneTask()
    {
        if (_tasks.Count == 0)
        {
            return false;
        }
        var t = _tasks.Dequeue();
        IsRunningTask = true;
        try
        {
            t();
            PerformCheckpoint();
            foreach (var p in _participants)
            {
                p.Commit();
            }
        }
        finally
        {
            IsRunningTask = false;
        }
        return true;
    }

    /// <summary>Runs queued tasks until none is left.</summary>
    public void RunUntilIdle()
    {
        int guard = 0;
        while (RunOneTask())
        {
            if (++guard > 100000)
            {
                throw new InvalidOperationException("the loop did not settle");
            }
        }
    }

    /// <summary>Runs a piece of "script" as one task and returns after the loop is idle.</summary>
    public void RunScript(Action script)
    {
        QueueTask(TaskSource.Miscellaneous, script);
        RunUntilIdle();
    }

    /// <summary>Queues a piece of "script" as a task without running it.</summary>
    public void QueueScript(Action script) => QueueTask(TaskSource.Miscellaneous, script);
}

/// <summary>A small event dispatcher: handlers by target and type, bubbling along the parent chain, and a log of every event.</summary>
internal sealed class TestDispatcher : IIdbEventDispatcher
{
    private readonly Dictionary<(IdbTarget, string), List<Action<IdbEvent, IdbTarget>>> _handlers = [];

    public List<string> Log { get; } = [];

    public Func<IdbTarget, string> Describe { get; set; } = t => t.GetType().Name;

    public void On(IdbTarget target, string type, Action<IdbEvent> handler) => On(target, type, (e, _) => handler(e));

    public void On(IdbTarget target, string type, Action<IdbEvent, IdbTarget> handler)
    {
        if (!_handlers.TryGetValue((target, type), out var list))
        {
            _handlers[(target, type)] = list = [];
        }
        list.Add(handler);
    }

    public bool Dispatch(IdbTarget target, IdbEvent e)
    {
        Log.Add(e.Type + "@" + Describe(target));
        bool threw = false;
        for (IdbTarget? t = target; t is not null; t = e.Bubbles ? t.GetTheParent() : null)
        {
            if (_handlers.TryGetValue((t, e.Type), out var list))
            {
                foreach (var h in list.ToArray())
                {
                    try
                    {
                        h(e, target);
                    }
                    catch (ScriptThrow)
                    {
                        threw = true;
                    }
                }
            }
            if (!e.Bubbles)
            {
                break;
            }
        }
        return threw;
    }
}

/// <summary>What a test handler throws to stand for a script exception.</summary>
internal sealed class ScriptThrow : Exception
{
}

/// <summary>One script context over a stub loop, a dispatcher and a backend, with helpers that read like the API calls they stand for.</summary>
internal sealed class IdbHarness
{
    public IdbHarness(IdbBackend? backend = null, StubLoop? loop = null)
    {
        Loop = loop ?? new StubLoop();
        Dispatcher = new TestDispatcher();
        Client = new IdbClient(Loop, Dispatcher, PlainValueModel.Instance);
        Backend = backend ?? new IdbBackend();
        Dispatcher.Describe = Name;
    }

    public StubLoop Loop { get; }

    public TestDispatcher Dispatcher { get; }

    public IdbClient Client { get; }

    public IdbBackend Backend { get; }

    private readonly Dictionary<IdbTarget, string> _names = [];

    public T Named<T>(string name, T target)
        where T : IdbTarget
    {
        _names[target] = name;
        return target;
    }

    private string Name(IdbTarget t) => _names.TryGetValue(t, out var n) ? n : t.GetType().Name;

    /// <summary>Opens a database; <paramref name="upgrade"/> runs inside the <c>upgradeneeded</c> event. Returns the connection once the open succeeded, or null (the error is in <paramref name="error"/>).</summary>
    public IdbConnection? Open(string name, long? version, Action<IdbConnection, Transaction, IdbEvent>? upgrade = null, string requestName = "open")
    {
        IdbConnection? conn = null;
        var req = Named(requestName, Backend.Open(Client, name, version));
        Dispatcher.On(req, "upgradeneeded", e => upgrade?.Invoke((IdbConnection)req.Result!, req.Transaction!, e));
        Dispatcher.On(req, "success", _ => conn = (IdbConnection)req.Result!);
        Loop.RunUntilIdle();
        return conn;
    }

    /// <summary>Opens a database and returns the request without waiting, for tests that look at the events in between.</summary>
    public OpenRequest OpenRequest(string name, long? version, Action<IdbConnection, Transaction, IdbEvent>? upgrade = null, string requestName = "open")
    {
        var req = Named(requestName, Backend.Open(Client, name, version));
        Dispatcher.On(req, "upgradeneeded", e => upgrade?.Invoke((IdbConnection)req.Result!, req.Transaction!, e));
        return req;
    }

    public static Dictionary<string, object?> Obj(params (string, object?)[] props)
    {
        var d = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (k, v) in props)
        {
            d[k] = v;
        }
        return d;
    }

    /// <summary>Waits for a request: runs the loop until idle and returns the request's result, or throws its error.</summary>
    public object? Result(Request r)
    {
        Loop.RunUntilIdle();
        if (r.Error is not null)
        {
            throw r.Error;
        }
        return r.Result;
    }
}
