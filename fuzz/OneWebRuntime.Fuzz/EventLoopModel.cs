using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Fuzz;

/// <summary>An invariant of the event loop did not hold. The fuzzer reports it as a crash.</summary>
internal sealed class InvariantException : Exception
{
    public InvariantException(string message)
        : base(message)
    {
    }

    public InvariantException()
    {
    }

    public InvariantException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Reads the input as a small program over the event loop: queue tasks of any source, queue microtasks from C# and from script
/// (promise reactions and <c>queueMicrotask</c>), set and clear timers, settle C# tasks into script promises, advance the clock and run
/// frames. Whatever the program does, the loop must keep its promises:
/// <list type="bullet">
/// <item>every microtask, from either language, runs exactly once and in the order it was queued (one FIFO);</item>
/// <item>tasks of one source run in the order they were queued, and none is lost;</item>
/// <item>every timer that was not cleared fires once;</item>
/// <item>the commit count does not change while a task, or the checkpoint that follows it, runs: one commit per task.</item>
/// </list>
/// </summary>
internal sealed class EventLoopModel
{
    private const int MaxOps = 300;
    private const int MaxDepth = 3;

    private readonly byte[] _data;
    private int _pos;
    private int _ops;
    private readonly ManualClock _clock = new(DateTimeOffset.UnixEpoch);
    private readonly ManualSynchronizationContext _host = new();
    private readonly ScriptingContext _page;
    private readonly CountingParticipant _commits = new();

    private int _microQueued;
    private readonly List<int> _microRan = [];
    private readonly int[] _taskQueued = new int[Enum.GetValues<TaskSource>().Length];
    private readonly int[] _taskLastRan;
    private int _tasksRan;
    private int _tasksQueuedTotal;
    private long _lastTask = -1;
    private int _lastCommits;
    private readonly Dictionary<int, int> _timers = [];
    private readonly HashSet<int> _timersFired = [];
    private int _timerSeq;
    private int _timersExpected;
    private readonly List<TaskCompletionSource<int>> _csTasks = [];
    private int _settledPromises;
    private int _settleExpected;

    public EventLoopModel(byte[] data)
    {
        _data = data;
        _taskLastRan = new int[_taskQueued.Length];
        Array.Fill(_taskLastRan, -1);
        var host = new WebHost { Clock = _clock, Scheduler = _clock, SynchronizationContext = _host, Console = new RecordingConsole() };
        _page = new ScriptingContext(host, new Uri("https://fuzz.test/"));
        _page.Loop.AddCommitParticipant(_commits);
        JsRealm js = _page.Realm.Js;
        js.DefineData(js.Global, "mark", JsValue.FromObject(js.NewFunction("mark", 1, (_, a) =>
        {
            Ran((int)js.ToNumber(a[0]));
            return JsValue.Undefined;
        })), JsAttributes.Method);
        js.DefineData(js.Global, "settled", JsValue.FromObject(js.NewFunction("settled", 0, (_, _) =>
        {
            _settledPromises++;
            return JsValue.Undefined;
        })), JsAttributes.Method);
    }

    private byte Next() => _pos < _data.Length ? _data[_pos++] : (byte)0;

    private bool More => _pos < _data.Length && _ops < MaxOps;

    public void Execute()
    {
        // The program runs inside tasks, so its effects interleave with the loop the way a page's would.
        while (More)
        {
            int count = 1 + (Next() % 4);
            TaskSource source = (TaskSource)(Next() % _taskQueued.Length);
            QueueTask(source, () => Program(count, 0));
            if (Next() % 3 == 0)
            {
                _host.RunUntilEmpty(50);
            }
        }
        Drain();
        Verify();
    }

    private void Program(int count, int depth)
    {
        for (int i = 0; i < count && More; i++)
        {
            _ops++;
            switch (Next() % 10)
            {
                case 0:
                    QueueTask((TaskSource)(Next() % _taskQueued.Length), () => Program(1 + (Next() % 3), depth + 1));
                    break;
                case 1:
                    int id1 = _microQueued++;
                    bool nest = depth < MaxDepth && Next() % 2 == 0;
                    _page.Loop.QueueMicrotask(() =>
                    {
                        Ran(id1);
                        if (nest)
                        {
                            Program(1, depth + 1);
                        }
                    });
                    break;
                case 2:
                    int id2 = _microQueued++;
                    Eval("Promise.resolve().then(() => mark(" + id2 + "))");
                    break;
                case 3:
                    int id3 = _microQueued++;
                    Eval("queueMicrotask(() => mark(" + id3 + "))");
                    break;
                case 4:
                    int handle = 0;
                    int delay = Next();
                    int key = _timerSeq++;
                    _timersExpected++;
                    handle = _page.Timers.SetTimeout(() =>
                    {
                        if (!_timersFired.Add(key))
                        {
                            throw new InvariantException("timer fired twice");
                        }
                        CheckNoCommitDuring();
                    }, delay);
                    _timers[key] = handle;
                    break;
                case 5:
                    if (_timers.Count > 0)
                    {
                        int k = Next() % _timerSeq;
                        if (_timers.Remove(k, out int h) && !_timersFired.Contains(k))
                        {
                            _page.Timers.Clear(h);
                            _timersExpected--;
                        }
                    }
                    break;
                case 6:
                    _clock.Advance(TimeSpan.FromMilliseconds(Next()));
                    break;
                case 7:
                    var tcs = new TaskCompletionSource<int>();
                    _csTasks.Add(tcs);
                    _settleExpected++;
                    JsValue promise = _page.Bridge.ToPromise(_page.Realm, tcs.Task, (_, v) => JsValue.FromNumber(v), TaskSource.Networking);
                    _page.Realm.Js.DefineData(_page.Realm.Js.Global, "p" + (_csTasks.Count - 1), promise);
                    Eval("p" + (_csTasks.Count - 1) + ".then(settled, settled)");
                    if (Next() % 2 == 0)
                    {
                        tcs.SetResult(1);
                    }
                    else
                    {
                        tcs.SetException(new InvalidOperationException("fuzz"));
                    }
                    break;
                case 8:
                    _page.Frames.Request(_ => CheckNoCommitDuring());
                    _clock.RunFrame();
                    break;
                default:
                    _page.Loop.Microtasks.PerformCheckpoint();
                    break;
            }
        }
    }

    private void Eval(string source)
    {
        _page.Realm.Js.Evaluate(source, "fuzz.js");
    }

    private void QueueTask(TaskSource source, Action body)
    {
        int index = (int)source;
        int seq = _taskQueued[index]++;
        _tasksQueuedTotal++;
        _page.Loop.QueueTask(source, () =>
        {
            if (seq <= _taskLastRan[index])
            {
                throw new InvariantException("tasks of source " + source + " ran out of order: " + seq + " after " + _taskLastRan[index]);
            }
            _taskLastRan[index] = seq;
            _tasksRan++;
            body();
        });
    }

    private void Ran(int id)
    {
        _microRan.Add(id);
        CheckNoCommitDuring();
    }

    private void CheckNoCommitDuring()
    {
        if (!_page.Loop.IsRunningTask)
        {
            _lastTask = -1;
            return;
        }
        // One value of TasksRun spans a task and the checkpoint after it: the commit count must not move inside it.
        if (_page.Loop.TasksRun == _lastTask && _commits.Count != _lastCommits)
        {
            throw new InvariantException("the document committed while a task or its checkpoint was running");
        }
        _lastTask = _page.Loop.TasksRun;
        _lastCommits = _commits.Count;
    }

    private void Drain()
    {
        for (int round = 0; round < 2000; round++)
        {
            _host.RunUntilEmpty(100_000);
            foreach (TaskCompletionSource<int> t in _csTasks)
            {
                t.TrySetResult(0);
            }
            _clock.RunFrame();
            _clock.Advance(TimeSpan.FromSeconds(1));
            if (_host.Pending == 0 && _page.Loop.PendingTasks == 0 && _page.Timers.ActiveCount == 0 && _page.Frames.PendingCount == 0)
            {
                break;
            }
        }
        _host.RunUntilEmpty(100_000);
    }

    private void Verify()
    {
        if (_microRan.Count != _microQueued)
        {
            throw new InvariantException("microtasks queued " + _microQueued + " but ran " + _microRan.Count);
        }
        for (int i = 1; i < _microRan.Count; i++)
        {
            if (_microRan[i] <= _microRan[i - 1])
            {
                throw new InvariantException("microtask " + _microRan[i] + " ran after " + _microRan[i - 1] + ": not first-in-first-out");
            }
        }
        if (_tasksRan != _tasksQueuedTotal)
        {
            throw new InvariantException("tasks queued " + _tasksQueuedTotal + " but ran " + _tasksRan);
        }
        if (_timersFired.Count != _timersExpected)
        {
            throw new InvariantException("timers expected " + _timersExpected + " but fired " + _timersFired.Count);
        }
        if (_settledPromises != _settleExpected)
        {
            throw new InvariantException("promises settled " + _settledPromises + " expected " + _settleExpected);
        }
        if (_commits.Count < _tasksRan)
        {
            throw new InvariantException("fewer commits (" + _commits.Count + ") than tasks (" + _tasksRan + ")");
        }
    }

    private sealed class CountingParticipant : ICommitParticipant
    {
        public int Count { get; private set; }

        public void Commit() => Count++;
    }
}
