# Workers

Dedicated and shared workers (HTML §10), module workers, `importScripts`, and the message plumbing between a worker and its owners.

## Model

- **One agent per worker.** A `WorkerAgent` owns a thread, a `ScriptingContext` in worker mode (a `DedicatedWorkerGlobalScope` or
  `SharedWorkerGlobalScope` as the global; no `Window`, no DOM), and its own HTML event loop on a blocking synchronization context. The
  realm is created on the worker thread and only registers the binding groups exposed to workers (`[Exposed=Worker]` and the worker
  sets of the IDL); a page that never makes a worker loads none of this.
- **Loading goes through the host resolver** as `ResourceKind.Worker` (and the module loader for module workers and `importScripts`).
  A script must be same-origin (`data:` and `blob:` carry their own origin). A `blob:` script is read from the creator's blob store when
  the worker is constructed. No MIME check is made on worker scripts (HTML checks the status only).
- **Messages.** `Worker.postMessage` and the worker's `postMessage` use an implicit `MessagePort` pair; ports live in `PortState`, entangled
  across threads and delivered on the owning loop. Structured clone and transfer (`ArrayBuffer`, `MessagePort`) apply; a transfer list that
  holds anything else (`ImageBitmap` apart, below) is a `DataCloneError`. `BroadcastChannel` reaches workers of the same storage key.
- **Delivery starts** when the worker's script has run; for a module worker, when its static import graph has been fetched and evaluated as
  far as the first top-level `await`. What was posted earlier waits. A listener added after that `await` misses it, as the specification says.
- **Bitmaps.** An `ImageBitmap` is cloned as a copy of its pixels; a transferred one moves and is closed at the sender, so no two threads
  write one surface. A closed bitmap, or one with another origin's pixels, is a `DataCloneError`, as is storing one.
- **Fonts.** `self.fonts.delete()` and `clear()` take a font out of the worker's canvas text. `document.fonts` cannot yet: the renderer
  has no way to unregister a font, so a page's text keeps a face it deleted.
- **Shared workers** are matched on (storage key, URL, name) per host storage; each connecting client gets its own port and a `connect`
  event (`data` is `""`, `source` and `ports[0]` are the new port). Errors of a shared worker stay in the worker; only a failed load
  fires `error` at the `SharedWorker`.
- **Errors.** An uncaught error that no `error` listener inside a dedicated worker cancels is fired as an `ErrorEvent` at the `Worker`
  object, then reported in the owner's environment if that handler does not cancel it. A script that does not parse, cannot be fetched
  or is a cross-origin script fires a plain `Event` named `error` at the worker object and ends the worker. `onerror` at a worker global
  is called with five arguments like `window.onerror`.
- **`terminate()` and `close()`.** `terminate()` stops the thread promptly, also in a busy loop, through the engine's `Terminate`, and
  cancels pending fetches. `close()` discards what is queued and ends the loop after the current task. Both release the thread; a
  worker whose owners are all gone ends too. `ScriptingContext.TerminateWorkers()` ends everything an environment started.
- **Time.** `WebHost.WorkerScheduler` picks the worker's timers and clock (the system scheduler when null). The headless page sets it to its
  virtual clock, and while a worker (or a worker of a worker) is starting, running or has tasks queued, the page waits for it in real
  time (up to 20 s per wait) before it moves the clock on.

## C# API

`new Worker(url, options)`, `PostMessage`, the `Message`/`Error` events and `Terminate()`, `new SharedWorker(url, name)` and `Port`, with the
usual `StructuredSerializeOptions` overload. A C# host can run a worker whose script is a JS asset served by its resolver (for example an
embedded asset archive).

## Limits and not done

- Shared memory needs cross-origin isolation, which is not implemented. No page, frame or worker has the `SharedArrayBuffer` constructor
  (`Atomics` is there), and a shared buffer made some other way cannot be cloned or sent: `DataCloneError`.
- `OffscreenCanvas` and `ImageData` are not yet transferable/cloneable across threads (they need serialization steps on the canvas seam).
- `WorkerGlobalScope.fonts`, `WorkerNavigator.permissions` and `createImageBitmap` in workers throw `PlatformMemberNotImplementedException`.
- Workers created from `<iframe>`/`data:` documents, `extendedLifetime` and worker CSP need documents and navigation (the website tier).
- Blob module imports inside a blob worker are not served; `JsLimitException` from very deep native re-entry (a worker constructed from a
  `toString` that creates a worker) is not catchable from script (engine behaviour).
- Under the headless virtual clock `Date.now()` inside a worker is virtual, so a script that spins on it for a fixed span (as
  `WorkerGlobalScope-close.html` does) sees the clock move from the page side; `performance.now()` reads 0 there.
