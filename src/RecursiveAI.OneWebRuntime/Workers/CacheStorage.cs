using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Workers;

/// <summary>
/// <c>CacheStorage</c> (Service Workers, CacheStorage): <c>caches</c>, the named request and response stores of an origin. It needs no
/// service worker. The caches live in the host's storage area for <see cref="Host.StorageKind.CacheStorage"/>, so the host decides where
/// they are kept and how large they may grow; a write the area refuses with an <see cref="System.IO.IOException"/> is a
/// <c>QuotaExceededError</c>.
/// </summary>
/// <remarks>Threading: event-loop thread of the document or worker; the tasks continue on it.</remarks>
public partial class CacheStorage
{
    private readonly CacheStore? _store;

    // No store: the origin is opaque, or the host gives it no storage. Every operation is then refused (Service Workers, CacheStorage).
    internal CacheStorage(CacheStore? store)
        : this() => _store = store;

    private static Task<T> Refused<T>() => Task.FromException<T>(WebErrors.Dom("Cache storage is not available to this origin.", "SecurityError"));

    /// <summary>The first response that answers the request, in the named cache or in the caches in the order they were made (<c>match()</c>).</summary>
    public virtual partial Task<Response?> Match(Union<Request, string> request, MultiCacheQueryOptions? options)
    {
        WebContext context = WebContext.Current;
        if (_store is not { } store)
        {
            return Refused<Response?>();
        }

        return CacheQueries.Run(context, () =>
        {
            Request query = CacheQueries.ToRequest(request);
            return store.ReadAsync(async lists =>
            {
                foreach (CacheList list in lists)
                {
                    if (options?.CacheName is { } name && !string.Equals(name, list.Name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    List<CacheEntry> found = CacheQueries.Find(list, query.Data, options);
                    if (found.Count > 0)
                    {
                        return CacheQueries.ToResponse(found[0], await store.BodyAsync(found[0]).ConfigureAwait(false));
                    }
                }

                return (CacheQueries.Answer?)null;
            });
        }, static answer => answer?.Make());
    }

    /// <summary>Whether a cache of that name exists (<c>has()</c>).</summary>
    public virtual partial Task<bool> Has(string cacheName)
    {
        ArgumentNullException.ThrowIfNull(cacheName);
        if (_store is not { } store)
        {
            return Refused<bool>();
        }

        return CacheQueries.Run(WebContext.Current, () => store.ReadAsync(lists => Task.FromResult(IndexOf(lists, cacheName) >= 0)), static has => has);
    }

    /// <summary>The cache of that name, made when there is none (<c>open()</c>).</summary>
    public virtual partial Task<Cache> Open(string cacheName)
    {
        ArgumentNullException.ThrowIfNull(cacheName);
        if (_store is not { } store)
        {
            return Refused<Cache>();
        }

        return CacheQueries.Run(WebContext.Current, () => store.WriteAsync(lists =>
        {
            int at = IndexOf(lists, cacheName);
            if (at >= 0)
            {
                return Task.FromResult((lists[at], false));
            }

            CacheList list = store.NewList(cacheName);
            lists.Add(list);
            return Task.FromResult((list, true));
        }), list => new Cache(store, list));
    }

    /// <summary>Removes the cache of that name; false when there is none (<c>delete()</c>). A <see cref="Cache"/> already open keeps working on what it held.</summary>
    public virtual partial Task<bool> Delete(string cacheName)
    {
        ArgumentNullException.ThrowIfNull(cacheName);
        if (_store is not { } store)
        {
            return Refused<bool>();
        }

        return CacheQueries.Run(WebContext.Current, () => store.WriteAsync(async lists =>
        {
            int at = IndexOf(lists, cacheName);
            if (at < 0)
            {
                return (false, false);
            }

            await store.DetachAsync(lists[at]).ConfigureAwait(false);
            lists.RemoveAt(at);
            return (true, true);
        }), static deleted => deleted);
    }

    /// <summary>The names of the caches, in the order they were made (<c>keys()</c>).</summary>
    public virtual partial Task<IReadOnlyList<string>> Keys()
    {
        if (_store is not { } store)
        {
            return Refused<IReadOnlyList<string>>();
        }

        return CacheQueries.Run(WebContext.Current, () => store.ReadAsync(lists =>
        {
            string[] names = new string[lists.Count];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = lists[i].Name;
            }

            return Task.FromResult<IReadOnlyList<string>>(names);
        }), static names => names);
    }

    private static int IndexOf(List<CacheList> lists, string name) => lists.FindIndex(l => string.Equals(l.Name, name, StringComparison.Ordinal));
}

/// <summary><c>Cache</c> (Service Workers, Cache): one named list of requests and their responses, from <see cref="CacheStorage.Open"/>.</summary>
/// <remarks>Threading: event-loop thread of the document or worker; the tasks continue on it.</remarks>
public partial class Cache
{
    private readonly CacheStore? _store;
    private readonly CacheList? _list;

    internal Cache(CacheStore store, CacheList list)
        : this() => (_store, _list) = (store, list);

    private (CacheStore, CacheList) Parts => (_store ?? throw new InvalidOperationException("This Cache did not come from caches.open()."), _list!);

    /// <summary>The first response that answers the request, or null (<c>match()</c>).</summary>
    public virtual partial Task<Response?> Match(Union<Request, string> request, CacheQueryOptions? options)
    {
        (CacheStore store, CacheList list) = Parts;
        return CacheQueries.Run(WebContext.Current, () =>
        {
            Request query = CacheQueries.ToRequest(request);
            return store.ReadAsync(async _ =>
            {
                List<CacheEntry> found = CacheQueries.Find(list, query.Data, options);
                return found.Count == 0 ? null : (CacheQueries.Answer?)CacheQueries.ToResponse(found[0], await store.BodyAsync(found[0]).ConfigureAwait(false));
            });
        }, static answer => answer?.Make());
    }

    /// <summary>Every response that answers the request, or every response of the cache (<c>matchAll()</c>).</summary>
    public virtual partial Task<IReadOnlyList<Response>> MatchAll(Union<Request, string>? request, CacheQueryOptions? options)
    {
        (CacheStore store, CacheList list) = Parts;
        return CacheQueries.Run(WebContext.Current, () =>
        {
            Request? query = request is { } given ? CacheQueries.ToRequest(given) : null;
            return store.ReadAsync(async _ =>
            {
                List<CacheQueries.Answer> answers = [];
                foreach (CacheEntry entry in query is null ? list.Entries : CacheQueries.Find(list, query.Data, options))
                {
                    answers.Add(CacheQueries.ToResponse(entry, await store.BodyAsync(entry).ConfigureAwait(false)));
                }

                return answers;
            });
        }, static answers =>
        {
            Response[] responses = new Response[answers.Count];
            for (int i = 0; i < responses.Length; i++)
            {
                responses[i] = answers[i].Make();
            }

            return (IReadOnlyList<Response>)responses;
        });
    }

    /// <summary>The requests of the cache, or those that match the given one, in the order they were put (<c>keys()</c>).</summary>
    public virtual partial Task<IReadOnlyList<Request>> Keys(Union<Request, string>? request, CacheQueryOptions? options)
    {
        (CacheStore store, CacheList list) = Parts;
        return CacheQueries.Run(WebContext.Current, () =>
        {
            Request? query = request is { } given ? CacheQueries.ToRequest(given) : null;
            return store.ReadAsync(_ => Task.FromResult<List<CacheEntry>>([.. query is null ? list.Entries : CacheQueries.Find(list, query.Data, options)]));
        }, static entries =>
        {
            Request[] requests = new Request[entries.Count];
            for (int i = 0; i < requests.Length; i++)
            {
                requests[i] = Request.FromCache(entries[i].Url, entries[i].RequestHeaders);
            }

            return (IReadOnlyList<Request>)requests;
        });
    }

    /// <summary>Removes the entries that match the request; false when none did (<c>delete()</c>).</summary>
    public virtual partial Task<bool> Delete(Union<Request, string> request, CacheQueryOptions? options)
    {
        (CacheStore store, CacheList list) = Parts;
        return CacheQueries.Run(WebContext.Current, () =>
        {
            Request query = CacheQueries.ToRequest(request);
            return store.WriteAsync(_ =>
            {
                List<CacheEntry> found = CacheQueries.Find(list, query.Data, options);
                foreach (CacheEntry entry in found)
                {
                    list.Entries.Remove(entry);
                    if (!list.Detached)
                    {
                        store.Drop(entry);
                    }
                }

                return Task.FromResult((found.Count > 0, found.Count > 0 && !list.Detached));
            });
        }, static deleted => deleted);
    }

    /// <summary>Stores a response under a request, replacing what matched it (<c>put()</c>). The response's body is read.</summary>
    public virtual partial Task Put(Union<Request, string> request, Response response)
    {
        ArgumentNullException.ThrowIfNull(response);
        (CacheStore store, CacheList list) = Parts;
        return CacheQueries.Run(WebContext.Current, async () =>
        {
            Request key = CacheQueries.ToRequest(request);
            CacheQueries.CheckStorable(key);
            FetchResponseData data = response.Data;
            CacheQueries.CheckStorable(data);
            if (data.Body is { IsUnusable: true })
            {
                throw WebErrors.TypeError("Failed to execute 'put' on 'Cache': Response body is already used");
            }

            // The body is read through its stream, which stays locked: script that holds it cannot read it again.
            _ = data.Body?.Stream;
            byte[]? body = data.Body is null ? null : await WebContext.Current.OnLoop(data.Body.ReadAllAsync()).ConfigureAwait(false);
            return await StoreAsync(store, list, [CacheQueries.ToEntry(key, data, body)]).ConfigureAwait(false);
        }, static stored => stored);
    }

    /// <summary>Fetches the request and stores its response (<c>add()</c>).</summary>
    public virtual partial Task Add(Union<Request, string> request) => AddAll([request]);

    /// <summary>Fetches every request and stores the responses, all or none (<c>addAll()</c>). A response that is not ok is a <c>TypeError</c>.</summary>
    public virtual partial Task AddAll(IReadOnlyList<Union<Request, string>> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        (CacheStore store, CacheList list) = Parts;
        return CacheQueries.Run(WebContext.Current, async () =>
        {
            Request[] keys = new Request[requests.Count];
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i] = CacheQueries.ToRequest(requests[i]);
                CacheQueries.CheckStorable(keys[i]);
            }

            WebContext context = WebContext.Current;
            Task<Response>[] fetches = new Task<Response>[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                fetches[i] = FetchApi.FetchAsync(keys[i], null);
            }

            CacheEntry[] entries = new CacheEntry[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                Response response = await context.OnLoop(fetches[i]).ConfigureAwait(false);
                if (!response.Ok)
                {
                    throw WebErrors.TypeError("Failed to execute 'addAll' on 'Cache': Request failed");
                }

                FetchResponseData data = response.Data;
                CacheQueries.CheckStorable(data);
                byte[]? body = data.Body is null ? null : await context.OnLoop(data.Body.ReadAllAsync()).ConfigureAwait(false);
                entries[i] = CacheQueries.ToEntry(keys[i], data, body);
            }

            return await context.OnLoop(StoreAsync(store, list, entries)).ConfigureAwait(false);
        }, static stored => stored);
    }

    // "Batch Cache Operations": each put removes what matches it; two of one batch that match each other are refused.
    private static Task<bool> StoreAsync(CacheStore store, CacheList list, CacheEntry[] entries) => store.WriteAsync(_ =>
    {
        List<CacheEntry> added = [];
        foreach (CacheEntry entry in entries)
        {
            FetchRequestData query = CacheQueries.Query(entry);
            foreach (CacheEntry earlier in added)
            {
                if (CacheQueries.Matches(query, earlier, null))
                {
                    throw WebErrors.Dom("Failed to execute 'addAll' on 'Cache': duplicate requests", "InvalidStateError");
                }
            }

            added.Add(entry);
        }

        foreach (CacheEntry entry in entries)
        {
            foreach (CacheEntry old in CacheQueries.Find(list, CacheQueries.Query(entry), null))
            {
                if (Array.IndexOf(entries, old) < 0)
                {
                    list.Entries.Remove(old);
                    if (!list.Detached)
                    {
                        store.Drop(old);
                    }
                }
            }

            list.Entries.Add(entry);
        }

        return Task.FromResult((true, !list.Detached));
    });
}

/// <summary>What the two cache interfaces share: request matching ("Query Cache") and the objects made from stored entries.</summary>
internal static class CacheQueries
{
    // A matched entry with its body: the Response object is made on the event loop.
    internal sealed record Answer(CacheEntry Entry, byte[]? Body)
    {
        internal Response Make()
        {
            FetchResponseData data = new()
            {
                Type = Entry.Type,
                Status = Entry.Status,
                StatusText = Entry.StatusText,
                Headers = Entry.ResponseHeaders.Clone(),
                Body = Body is null ? null : new FetchBody(Body),
            };
            foreach (string url in Entry.ResponseUrls)
            {
                if (UrlParser.Parse(url, null) is { } parsed)
                {
                    data.UrlList.Add(parsed);
                }
            }

            return Response.FromData(data);
        }
    }

    // Runs an operation so that a failure rejects the promise and both outcomes arrive on the event loop.
    internal static async Task<TResult> Run<T, TResult>(WebContext context, Func<Task<T>> operation, Func<T, TResult> finish)
    {
        Task<T> task;
        try
        {
            task = operation();
        }
        catch (Exception e)
        {
            task = Task.FromException<T>(e);
        }

        return finish(await context.OnLoop(task));
    }

    internal static Request ToRequest(Union<Request, string> request) => request.Is1 ? request.As1() : new Request(request.As2());

    internal static void CheckStorable(Request request)
    {
        if (request.Data.Url.Scheme is not ("http" or "https"))
        {
            throw WebErrors.TypeError("Only http and https requests can be cached, not " + request.Data.Url.Scheme);
        }

        if (request.Data.Method != "GET")
        {
            throw WebErrors.TypeError("Only GET requests can be cached, not " + request.Data.Method);
        }
    }

    internal static void CheckStorable(FetchResponseData response)
    {
        if (response.Status == 206)
        {
            throw WebErrors.TypeError("A partial response (206) cannot be cached");
        }

        foreach (string field in VaryOf(response.Headers))
        {
            if (field == "*")
            {
                throw WebErrors.TypeError("A response with Vary: * cannot be cached");
            }
        }
    }

    internal static CacheEntry ToEntry(Request request, FetchResponseData response, byte[]? body)
    {
        string[] urls = new string[response.UrlList.Count];
        for (int i = 0; i < urls.Length; i++)
        {
            urls[i] = response.UrlList[i].Serialize();
        }

        return new CacheEntry
        {
            Url = request.Data.Url.Serialize(),
            RequestHeaders = request.Data.Headers.Clone(),
            Type = response.Type,
            Status = response.Status,
            StatusText = response.StatusText,
            ResponseUrls = urls,
            ResponseHeaders = response.Headers.Clone(),
            Body = body,
            BodyLength = body?.Length ?? 0,
        };
    }

    internal static Answer ToResponse(CacheEntry entry, byte[]? body) => new(entry, body);

    internal static List<CacheEntry> Find(CacheList list, FetchRequestData query, CacheQueryOptions? options)
    {
        List<CacheEntry> found = [];
        foreach (CacheEntry entry in list.Entries)
        {
            if (Matches(query, entry, options))
            {
                found.Add(entry);
            }
        }

        return found;
    }

    // A stored entry's request as a query, made without script objects: a batch runs where the store's work does.
    internal static FetchRequestData Query(CacheEntry entry) => new() { UrlList = [UrlParser.Parse(entry.Url, null)!], Headers = entry.RequestHeaders };

    // Service Workers "Request Matches Cached Item".
    internal static bool Matches(FetchRequestData query, CacheEntry entry, CacheQueryOptions? options)
    {
        if (options?.IgnoreMethod != true && query.Method != "GET")
        {
            return false;
        }

        if (!string.Equals(Comparable(query.Url, options), Comparable(UrlParser.Parse(entry.Url, null)!, options), StringComparison.Ordinal))
        {
            return false;
        }

        if (options?.IgnoreVary == true)
        {
            return true;
        }

        foreach (string field in VaryOf(entry.ResponseHeaders))
        {
            if (field == "*" || !string.Equals(entry.RequestHeaders.Get(field), query.Headers.Get(field), StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string Comparable(UrlRecord url, CacheQueryOptions? options)
    {
        string text = url.Serialize(excludeFragment: true);
        int query = options?.IgnoreSearch == true ? text.IndexOf('?', StringComparison.Ordinal) : -1;
        return query < 0 ? text : text[..query];
    }

    private static string[] VaryOf(HeaderList headers) =>
        headers.Get("vary")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
}
