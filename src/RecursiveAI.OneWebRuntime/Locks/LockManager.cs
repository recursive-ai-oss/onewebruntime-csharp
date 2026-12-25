using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Bindings;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Locks
{
    /// <summary>One request for a lock, and the lock once granted (Web Locks).</summary>
    internal sealed class LockRequest
    {
        public required ScriptingContext Context;
        public required string Key;
        public required string Name;
        public required LockMode Mode;
        public required string Client;
        public required LockGrantedCallback Callback;
        public required TaskCompletionSource<object?> Done;
        public bool Held;

        // Set once the callback is being called; an abort after that changes nothing.
        public bool Started;
    }

    /// <summary>
    /// The locks of every document and worker that shares a storage resolver, kept apart by storage key. Callbacks run as tasks of the
    /// requester's event loop, so agents on other threads can share it.
    /// </summary>
    internal sealed class LockRegistry
    {
        private static readonly ConditionalWeakTable<IStorageResolver, LockRegistry> Registries = new();
        private static long s_clients;

        private readonly List<LockRequest> _held = [];
        private readonly List<LockRequest> _pending = [];
        private readonly Dictionary<ScriptingContext, string> _clients = [];

        public static LockRegistry For(ScriptingContext context) => Registries.GetValue(context.Host.Storage, static _ => new LockRegistry());

        public string Client(ScriptingContext context)
        {
            lock (this)
            {
                if (!_clients.TryGetValue(context, out string? id))
                {
                    _clients[context] = id = "client-" + Interlocked.Increment(ref s_clients).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                return id;
            }
        }

        // Whether a request for this name would be granted now, coming after whatever is already waiting for it.
        private bool Grantable(LockRequest request)
        {
            foreach (LockRequest held in _held)
            {
                if (held.Key == request.Key && held.Name == request.Name && (held.Mode == LockMode.Exclusive || request.Mode == LockMode.Exclusive))
                {
                    return false;
                }
            }

            foreach (LockRequest ahead in _pending)
            {
                if (ReferenceEquals(ahead, request))
                {
                    break;
                }

                if (ahead.Key == request.Key && ahead.Name == request.Name)
                {
                    return false;
                }
            }

            return true;
        }

        public void Request(LockRequest request, bool ifAvailable, bool steal)
        {
            lock (this)
            {
                if (steal)
                {
                    foreach (LockRequest held in _held.FindAll(h => h.Key == request.Key && h.Name == request.Name))
                    {
                        _held.Remove(held);
                        held.Context.Loop.QueueTask(TaskSource.Miscellaneous, () => held.Done.TrySetException(new DomException("The lock was broken by another request with the steal option.", "AbortError")));
                    }

                    Grant(request);
                    return;
                }

                if (ifAvailable && !Grantable(request))
                {
                    request.Context.Loop.QueueTask(TaskSource.Miscellaneous, () => Run(request, null));
                    return;
                }

                _pending.Add(request);
                Process();
            }
        }

        private void Grant(LockRequest request)
        {
            request.Held = true;
            _held.Add(request);
            var granted = new Lock(request.Name, request.Mode);
            request.Context.Loop.QueueTask(TaskSource.Miscellaneous, () => Run(request, granted));
        }

        private void Process()
        {
            for (int i = 0; i < _pending.Count; i++)
            {
                LockRequest request = _pending[i];
                if (Grantable(request))
                {
                    _pending.RemoveAt(i--);
                    Grant(request);
                }
            }
        }

        // The callback holds the lock until the promise it returns settles; request() settles the same way, after the release.
        private async void Run(LockRequest request, Lock? granted)
        {
            lock (this)
            {
                // Aborted between the grant and this task.
                if (request.Done.Task.IsCompleted)
                {
                    return;
                }

                request.Started = true;
            }

            try
            {
                object? result = await request.Callback(granted).ConfigureAwait(true);
                Free(request);
                request.Done.TrySetResult(result);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Free(request);
                request.Done.TrySetException(e);
            }
        }

        private void Free(LockRequest request)
        {
            lock (this)
            {
                if (_held.Remove(request) || _pending.Remove(request))
                {
                    Process();
                }
            }
        }

        public void Withdraw(LockRequest request, Exception reason)
        {
            lock (this)
            {
                if (request.Started || !(_held.Remove(request) || _pending.Remove(request)))
                {
                    return;
                }

                Process();
            }

            request.Done.TrySetException(reason);
        }

        public LockManagerSnapshot Query(string key)
        {
            lock (this)
            {
                return new LockManagerSnapshot { Held = Infos(_held, key), Pending = Infos(_pending, key) };
            }
        }

        private static List<LockInfo> Infos(List<LockRequest> requests, string key)
        {
            var infos = new List<LockInfo>();
            foreach (LockRequest r in requests)
            {
                if (r.Key == key)
                {
                    infos.Add(new LockInfo { Name = r.Name, Mode = r.Mode, ClientId = r.Client });
                }
            }

            return infos;
        }

        // Whether the document or worker has a lock or waits for one.
        public static bool Holds(ScriptingContext context)
        {
            if (!Registries.TryGetValue(context.Host.Storage, out LockRegistry? registry))
            {
                return false;
            }

            lock (registry)
            {
                return registry._held.Exists(r => ReferenceEquals(r.Context, context)) || registry._pending.Exists(r => ReferenceEquals(r.Context, context));
            }
        }

        // A document that goes away or a worker that ends gives up what it holds and waits for.
        public static void Release(ScriptingContext context)
        {
            if (!Registries.TryGetValue(context.Host.Storage, out LockRegistry? registry))
            {
                return;
            }

            lock (registry)
            {
                registry._clients.Remove(context);
                if (registry._held.RemoveAll(r => ReferenceEquals(r.Context, context)) + registry._pending.RemoveAll(r => ReferenceEquals(r.Context, context)) > 0)
                {
                    registry.Process();
                }
            }
        }
    }

    /// <summary><c>LockManager</c> (Web Locks): <c>navigator.locks</c>.</summary>
    public partial class LockManager
    {
        private readonly ScriptingContext? _context;

        internal LockManager(ScriptingContext context)
            : this() => _context = context;

        private ScriptingContext Context => _context ?? throw new InvalidOperationException("This LockManager has no environment.");

        /// <summary><c>request(name, callback)</c>: an exclusive lock.</summary>
        public virtual partial Task<object?> Request(string name, LockGrantedCallback callback) => Request(name, new LockOptions(), callback);

        /// <summary><c>request(name, options, callback)</c>.</summary>
        public virtual partial Task<object?> Request(string name, LockOptions options, LockGrantedCallback callback)
        {
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(callback);
            var done = new TaskCompletionSource<object?>(ImmediatePromiseState.Instance);
            string? refused =
                name.StartsWith('-') ? "Names cannot start with '-'."
                : options.Steal && options.IfAvailable ? "The 'steal' and 'ifAvailable' options cannot be used together."
                : options.Steal && options.Mode != LockMode.Exclusive ? "The 'steal' option needs an exclusive lock."
                : options.Signal is not null && (options.Steal || options.IfAvailable) ? "The 'signal' option cannot be used with 'steal' or 'ifAvailable'."
                : null;
            if (refused is not null)
            {
                done.SetException(new DomException(refused, "NotSupportedError"));
                return done.Task;
            }

            AbortSignal? signal = options.Signal;
            if (signal is { Aborted: true })
            {
                done.SetException(Reason(signal));
                return done.Task;
            }

            LockRegistry registry = LockRegistry.For(Context);
            var request = new LockRequest
            {
                Context = Context,
                Key = Context.StorageKey,
                Name = name,
                Mode = options.Mode,
                Client = registry.Client(Context),
                Callback = callback,
                Done = done,
            };
            signal?.AddAlgorithm(() => registry.Withdraw(request, Reason(signal)));
            registry.Request(request, options.IfAvailable, options.Steal);
            return done.Task;
        }

        /// <summary><c>query()</c>: the locks held and waited for by the documents and workers of this storage key.</summary>
        public virtual partial Task<LockManagerSnapshot> Query() => Task.FromResult(LockRegistry.For(Context).Query(Context.StorageKey));

        private Exception Reason(AbortSignal signal) =>
            signal.Reason switch
            {
                Exception e => e,
                OneEcma.JsValue v => new JsRejectedException(v, "The request was aborted."),
                var other => new JsRejectedException(Out.Any(Context.Realm, other), "The request was aborted."),
            };
    }

    /// <summary><c>Lock</c> (Web Locks): a granted lock.</summary>
    public partial class Lock
    {
        private readonly string _name = "";
        private readonly LockMode _mode;

        internal Lock(string name, LockMode mode)
            : this()
        {
            _name = name;
            _mode = mode;
        }

        /// <summary><c>name</c>.</summary>
        public virtual partial string Name => _name;

        /// <summary><c>mode</c>.</summary>
        public virtual partial LockMode Mode => _mode;
    }
}

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class Navigator
    {
        private Locks.LockManager? _locks;

        /// <summary><c>navigator.locks</c>.</summary>
        public virtual partial Locks.LockManager Locks => _locks ??= new Locks.LockManager(Context);
    }

    public partial class WorkerNavigator
    {
        private Locks.LockManager? _locks;

        /// <summary><c>navigator.locks</c>.</summary>
        public virtual partial Locks.LockManager Locks => _locks ??= new Locks.LockManager(Context);
    }
}
