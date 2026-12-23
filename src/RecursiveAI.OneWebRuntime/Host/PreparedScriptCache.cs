using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// External and module scripts, parsed off the event loop's thread as soon as they are fetched and kept for the documents, frames and
/// pages that load the same script again. Set one on <see cref="WebHost.PreparedScripts"/>; hosts that share it share the parses.
/// </summary>
/// <remarks>
/// <para>An entry is found by the name the script runs under, its exact text and whether it is a module, so it saves parsing and nothing
/// else: every load still fetches and is checked (status, integrity, CORS, MIME type, Content Security Policy) before its entry is used.</para>
/// <para>The least recently used entries are dropped beyond <see cref="MaxBytes"/>. Thread-safe.</para>
/// </remarks>
public sealed class PreparedScriptCache
{
    // A syntax tree takes from 1 to 10 bytes a character, more the more of the script has run, besides the two of the text.
    private const int BytesPerCharacter = 8;

    // Parsing is all processor work: a few at a time leave the pool's threads and the processors to the rest.
    private static readonly TaskScheduler Workers =
        new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, Math.Clamp(Environment.ProcessorCount - 1, 1, 4)).ConcurrentScheduler;

    private readonly record struct Key(string Name, string Source, bool IsModule);

    private readonly Lock _gate = new();
    private readonly Dictionary<Key, LinkedListNode<(Key Key, Lazy<PreparedSource?> Parse)>> _entries = [];
    private readonly LinkedList<(Key Key, Lazy<PreparedSource?> Parse)> _used = new(); // most recently used first
    private long _bytes;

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

    // The parse of a script, started if it is new. Its Value waits for a parse under way, or does one that has not started on the
    // caller's thread, so nobody waits in line; it is null when preparing failed, and the text is then run as it is.
    internal Lazy<PreparedSource?> Load(string name, string source, bool isModule)
    {
        var key = new Key(name, source, isModule);
        Lazy<PreparedSource?> parse;
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out LinkedListNode<(Key Key, Lazy<PreparedSource?> Parse)>? found))
            {
                _used.Remove(found);
                _used.AddFirst(found);
                return found.Value.Parse;
            }
            parse = new Lazy<PreparedSource?>(() => Parse(key));
            long cost = Cost(key);
            if (cost <= MaxBytes)
            {
                TrimLocked(MaxBytes - cost);
                _entries.Add(key, _used.AddFirst((key, parse)));
                _bytes += cost;
            }
        }
        _ = Task.Factory.StartNew(static state => _ = ((Lazy<PreparedSource?>)state!).Value, parse, CancellationToken.None, TaskCreationOptions.DenyChildAttach, Workers);
        return parse;
    }

    private PreparedSource? Parse(Key key)
    {
        try
        {
            return key.IsModule ? PreparedSource.Module(key.Source, key.Name) : PreparedSource.Script(key.Source, key.Name);
        }
#pragma warning disable CA1031 // Whatever went wrong, running the text reports it where it belongs.
        catch (Exception)
#pragma warning restore CA1031
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out LinkedListNode<(Key Key, Lazy<PreparedSource?> Parse)>? node))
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

    private void Remove(LinkedListNode<(Key Key, Lazy<PreparedSource?> Parse)> node)
    {
        _used.Remove(node);
        _entries.Remove(node.Value.Key);
        _bytes -= Cost(node.Value.Key);
    }
}
