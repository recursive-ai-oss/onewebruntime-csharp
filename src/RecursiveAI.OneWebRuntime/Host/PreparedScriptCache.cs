using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// External and module scripts, parsed off the event loop's thread as soon as they are fetched and kept for the documents, frames,
/// workers and pages that load the same script again, classic workers' own scripts and what they import with <c>importScripts</c>
/// among them. Set one on <see cref="WebHost.PreparedScripts"/>; hosts that share it share the parses.
/// </summary>
/// <remarks>
/// <para>An entry is found by the name the script runs under, its exact text and whether it is a module, so it saves parsing and nothing
/// else: every load still fetches and is checked (status, integrity, CORS, MIME type, Content Security Policy) before its entry is used.</para>
/// <para>The least recently used entries are dropped beyond <see cref="MaxBytes"/>. A script with a <c>blob:</c> URL is not kept: the
/// address is a new one each time, so its entry would not be used again and would displace ones that are. Thread-safe.</para>
/// </remarks>
public sealed class PreparedScriptCache
{
    // A syntax tree takes from 1 to 10 bytes a character, more the more of the script has run, besides the two of the text.
    private const int BytesPerCharacter = 8;

    // Parsing is all processor work: a few at a time leave the pool's threads and the processors to the rest.
    private static readonly TaskScheduler Workers =
        new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, Math.Clamp(Environment.ProcessorCount - 1, 1, 4)).ConcurrentScheduler;

    // Text from this length on is worth a turn of the event loop to wait for: a shorter one parses in a few milliseconds.
    private const int AwaitedFrom = 32 * 1024;

    // A script's parse. Value waits for a parse under way, or does one that has not started on the caller's thread.
    internal sealed class Parsing(Func<PreparedSource?> parse, Task done, int length, bool isModule) : Lazy<PreparedSource?>(parse)
    {
        private int _queued;
        private int _claimed; // one thread of those started here makes the parse; the others leave it alone

        public bool IsModule => isModule;

        // Parses on a worker, in its turn.
        public void Start()
        {
            if (Interlocked.Exchange(ref _queued, 1) == 0)
            {
                Run(TaskCreationOptions.DenyChildAttach, Workers);
            }
        }

        // For a parse the parser or a synchronous call stands for: a thread of its own, ahead of those waiting for a worker. Does nothing
        // when a thread has the parse already.
        public void Hurry()
        {
            if (!IsValueCreated && Volatile.Read(ref _claimed) == 0 && !OperatingSystem.IsBrowser())
            {
                Run(TaskCreationOptions.DenyChildAttach | TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
        }

        private void Run(TaskCreationOptions options, TaskScheduler scheduler) => _ = Task.Factory.StartNew(
            static state =>
            {
                var parsing = (Parsing)state!;
                if (Interlocked.Exchange(ref parsing._claimed, 1) == 0)
                {
                    _ = parsing.Value;
                }
            },
            this,
            CancellationToken.None,
            options,
            scheduler);

        // What an event loop waits for before it runs the script, so that reading Value does not hold its thread; it ends when the parse
        // has, whichever thread made it, and does not fail. Null when the script can run now: parsed, short, or in a browser, where there
        // is one thread and the parse is made when it is asked for.
        public Task? Pending
        {
            get
            {
                if (IsValueCreated || length < AwaitedFrom || OperatingSystem.IsBrowser())
                {
                    return null;
                }

                Start();
                return done;
            }
        }
    }

    // Runs on the parsing thread before each parse, for tests that hold one back.
    internal Action<string>? BeforeParse { get; set; }

    private readonly record struct Key(string Name, string Source, bool IsModule);

    private readonly Lock _gate = new();
    private readonly Dictionary<Key, LinkedListNode<(Key Key, Parsing Parse)>> _entries = [];
    private readonly LinkedList<(Key Key, Parsing Parse)> _used = new(); // most recently used first
    private long _bytes;
    private int _parses;

    /// <summary>Creates a cache.</summary>
    /// <param name="maxBytes">The most memory its entries may take, by estimate from the length of their text.</param>
    public PreparedScriptCache(long maxBytes = 64 << 20)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        MaxBytes = maxBytes;
    }

    /// <summary>The most memory the entries may take, by estimate. A script larger than this is parsed ahead but not kept.</summary>
    public long MaxBytes { get; }

    /// <summary>The estimate of the memory the entries take.</summary>
    public long Bytes
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    /// <summary>The number of scripts kept.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// Starts parsing a script on another thread, unless it is here already. For a host that has the bytes of a script before a document
    /// asks for it; documents do this themselves for what they fetch.
    /// </summary>
    /// <param name="url">The absolute URL the script will run under.</param>
    /// <param name="source">The script's text, decoded as the load will decode it (a different text is only a wasted parse).</param>
    /// <param name="isModule">True for a module script.</param>
    public void Prepare(string url, string source, bool isModule = false)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(source);
        Load(url, source, isModule);
    }

    /// <summary>Drops the least recently used entries until <see cref="Bytes"/> is at most <paramref name="maxBytes"/>.</summary>
    /// <param name="maxBytes">The estimate to get down to; 0 empties the cache.</param>
    public void Trim(long maxBytes = 0)
    {
        lock (_gate)
        {
            TrimLocked(maxBytes);
        }
    }

    // How many parses this cache has made, for tests.
    internal int Parses => Volatile.Read(ref _parses);

    // The parse of a script, started if it is new, or left to the caller who is about to wait for it when ahead is false. Its Value is null
    // when preparing failed, and the text is then run as it is.
    internal Parsing Load(string name, string source, bool isModule, bool ahead = true)
    {
        var key = new Key(name, source, isModule);
        Parsing parse;
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out LinkedListNode<(Key Key, Parsing Parse)>? found))
            {
                _used.Remove(found);
                _used.AddFirst(found);
                return found.Value.Parse;
            }
            var done = new TaskCompletionSource();
            parse = new Parsing(
                () =>
                {
                    try
                    {
                        return Parse(key);
                    }
                    finally
                    {
                        done.TrySetResult();
                    }
                },
                done.Task,
                source.Length,
                isModule);
            long cost = Cost(key);
            if (cost <= MaxBytes && !name.StartsWith("blob:", StringComparison.Ordinal))
            {
                TrimLocked(MaxBytes - cost);
                _entries.Add(key, _used.AddFirst((key, parse)));
                _bytes += cost;
            }
        }
        if (ahead)
        {
            parse.Start();
        }

        return parse;
    }

    private PreparedSource? Parse(Key key)
    {
        Interlocked.Increment(ref _parses);
        try
        {
            BeforeParse?.Invoke(key.Name);
            return key.IsModule ? PreparedSource.Module(key.Source, key.Name) : PreparedSource.Script(key.Source, key.Name);
        }
#pragma warning disable CA1031 // Whatever went wrong, running the text reports it where it belongs.
        catch (Exception)
#pragma warning restore CA1031
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out LinkedListNode<(Key Key, Parsing Parse)>? node))
                {
                    Remove(node);
                }
            }
            return null;
        }
    }

    private static long Cost(Key key) => (long)key.Source.Length * BytesPerCharacter + key.Name.Length * 2L;

    private void TrimLocked(long maxBytes)
    {
        while (_bytes > maxBytes && _used.Last is { } last)
        {
            Remove(last);
        }
    }

    private void Remove(LinkedListNode<(Key Key, Parsing Parse)> node)
    {
        _used.Remove(node);
        _entries.Remove(node.Value.Key);
        _bytes -= Cost(node.Value.Key);
    }
}
