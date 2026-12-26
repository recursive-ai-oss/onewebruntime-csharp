# Web Storage, IndexedDB, the Cache API and the storage manager

How the storage APIs are built, what they depend on in the host, and where they differ from the specifications.

## Layers

1. **Engine** (`IndexedDb/Engine`, internal): the IndexedDB algorithms of the specification on plain engine values — keys and key ranges, key paths, stores, indexes, cursors, transactions with the spec's scheduling and cleanup, the upgrade flow and connection queues. It persists through OneLite (`OneLitePersistence`) over the host's `IStorageArea`. It knows nothing about script: values go through an `IIdbValueModel` (structured clone, key conversion, key-path evaluation).
2. **Platform objects** (`IndexedDb/IDB*.cs`): the hand-written parts of the generated `IDBFactory`, `IDBOpenDBRequest`, `IDBRequest`, `IDBDatabase`, `IDBTransaction`, `IDBObjectStore`, `IDBIndex`, `IDBCursor`, `IDBCursorWithValue`, `IDBKeyRange`, `IDBRecord` and `IDBVersionChangeEvent`. Each wraps one engine object; the engine object holds its wrapper, so there is one C# object per request, transaction, store handle and so on.
3. **Document wiring** (`Html/DocumentStorage.cs`, `Window.Storage.cs`, `Navigator.cs`): `window.localStorage`, `sessionStorage`, `indexedDB` and `navigator.storage`, made on first use from the document's URL, the host and the event loop.

## The Cache API

`caches` (Service Workers, the Cache API) works in documents and workers without service workers: `CacheStorage` and `Cache` over our `Request` and `Response` (`Workers/CacheStorage.cs`, `Workers/CacheStore.cs`).

- One set of caches per storage key, in the area `WebHost.Storage` gives for `StorageKind.CacheStorage`: an `index` blob with every entry's request and response headers, and one `body-N` blob per body. The host decides where that lives and how large it may grow; a write it refuses with an `IOException` is a `QuotaExceededError` and leaves the caches as they were.
- Operations of one key run one at a time. Every change rewrites the index, so a cache with very many entries costs time on each change; `addAll` rewrites it once.
- A `Cache` object of a deleted cache keeps working on what it held, in memory.
- An opaque origin, or a host without storage for the key, has a `caches` object whose operations all reject with `SecurityError`.
- Response bodies are read whole when stored. `estimate()` counts their bytes.

## IndexedDB on disk

The databases of one storage key are one OneLite file, `indexeddb.sqlite`, with a rollback journal, in the area for `StorageKind.IndexedDb`. A committed transaction is one SQL transaction.

- One transaction may write 128 MiB of record values, keys and index entries (with 64 bytes counted for each). A larger one aborts with `QuotaExceededError` and leaves what was saved. Deleting records, stores and databases does not count.
- No page reaches the database file before the commit. OneLite 1.0.1 can damage data saved earlier when a transaction of more than about 2 MB does not complete (rolled back, or the process killed) after its page cache has overflowed into the file, so the cache is sized to hold a whole transaction and the file refuses writes until the commit (`QuotaExceededError`).
- A file that cannot be read fails `open`, `databases()` and `deleteDatabase` with `UnknownError`; a write that finds damage aborts its transaction with `UnknownError`. `deleteDatabase` of a damaged file deletes the file. Other databases of the same key that are in memory are written to a new one; if the file could not be read at all, they are lost with it. Other storage keys have their own files.
- The file has no checksums: damage that leaves its structure intact is not noticed.
- A process that is killed keeps what was committed if the host's streams hand flushed bytes to the operating system. Surviving a loss of power is up to the host's `Flush`.

## Events and errors

- Events go through the real DOM dispatcher. A request, a transaction and a database are event targets whose "get the parent" is request → transaction → database (IndexedDB §4), so capture and bubble listeners on the transaction and the database see their requests' events.
- A listener that throws is reported to the loop's error reporting and aborts the transaction (IndexedDB §5.9, §5.10); the transaction's `error` is `AbortError`.
- The engine's errors are mapped to the platform's DOM exception in one place (`IdbErrors`); a public member throws it, and `request.Error` / `transaction.Error` return a `DOMException` object with the same name and message. A bad argument that script would see as a `TypeError` is an `ArgumentException`.
- C# calls see "no value" as `null`. An optional `key` argument that is `null` counts as absent.

## Storage key, host seams

- The storage key is the document's serialized origin. A document whose origin is opaque (anything but `http`, `https`, `ws`, `wss`, `ftp`) has no storage: the accessors throw `SecurityError`.
- Every location is asked from `WebHost.Storage` (`IStorageResolver`): `LocalStorage` and `SessionStorage` keep one small blob each, `IndexedDb` keeps its database through OneLite. Documents of one host and key share one area object, so a change in one is seen by the other and fires a `storage` event at the other's window.
- Those documents may run on different threads. Each Web Storage call is atomic; a sequence of calls is not. Events are queued in the order of the writes. Saves of one area never overlap, and a damaged blob loads as far as it can be read.
- Session storage belongs to a script environment; two environments of one origin do not share it.
- `navigator.storage.persist()` asks `WebHost.Permissions` for `persistent-storage`; the answer is remembered per resolver and origin for `persisted()`.
- `estimate()` asks the resolver when it also implements `IStorageQuota`; otherwise usage is the engine's own count (Web Storage code units × 2 plus the bytes of IndexedDB records held in memory) and the quota is 1 GiB.

## Limits and deviations

- Web Storage quota is 5 Mi UTF-16 code units of keys plus values per area. The number is the common browser limit and has not been measured against Chrome here.
- All databases of a storage key are loaded into memory when the key is first opened; very large databases cost memory. Temporary sorting uses nothing beyond the in-memory lists.
- A database whose first upgrade never committed is treated as absent (observed in Chrome); the specification keeps version 0.
- Durability hints are stored and reported but advisory.
- `getAll()` with `prev` directions returns records in descending order, as the specification's retrieval steps read; unchecked against Chrome for `prevunique` with a count.
- Until the document's script realm provides its own value model, C# values are stored with a plain model: `null`, booleans, numbers, strings, `DateTime`, `byte[]`, lists and `Dictionary<string, object?>`.
- `Statement.ClearBindings()` in OneLite throws on statements without parameters; the persistence layer avoids the call (marked `Workaround:` in the source).
