# Networking

Fetch, `XMLHttpRequest`, `WebSocket` and `EventSource` are implemented once in C# (`OneWebRuntime.Fetch`, `OneWebRuntime.Html`) and reach the outside world only through the host's resolver (`IResourceResolver`). Nothing in the engine opens a socket. A host that does not install a resolver gets `DenyAllResolver`: every request is a network error.

## What each API does

| API | Spec | Notes |
|---|---|---|
| `Headers`, `Request`, `Response`, `fetch()` | Fetch | Guards and forbidden names, body mixin (`Text`, `Json`, `ArrayBuffer`, `Blob`, `FormData`, `Bytes`), `Clone` tees the body, `Response.Error/Redirect/Json`, redirect modes `follow`/`error`/`manual` with the 20-redirect limit, integrity metadata, `AbortSignal` cancellation. |
| Schemes | Fetch §4 | `http(s)` through the resolver, `data:` (media type serialized the way Chrome does: parameter values lowercased, `text/plain;charset=us-ascii` when none), `blob:` through the document's blob URL store, `about:blank`. |
| `XMLHttpRequest` | XHR | States, `open/send/abort`, upload and download `ProgressEvent`s in the standard's order, `responseType` text/json/arraybuffer/blob/document (HTML only), `overrideMimeType`, `getAllResponseHeaders`, `withCredentials`, timeout (`TimeoutMilliseconds`, see below). |
| `WebSocket` | WebSockets | Over `IWebSocketChannel`; `binaryType`, `bufferedAmount`, close codes and reasons, `error` then `close(1006)` for a dropped connection. |
| `EventSource` | HTML §9.2 | `EventStreamParser` (bounded: lines and events are capped at 16 MiB), reconnection through the host scheduler, `Last-Event-ID`, named events, `MessageEvent`. |

All tasks queue on the event loop's networking task source. Nothing blocks the loop thread except synchronous XHR (below).

## App-tier policy

An application's documents are same-origin with their assets. CORS is enforced by the engine (Fetch Standard): a response of another origin is readable only if it says so, requests a form could not make are preflighted, and `crossorigin` subresources are checked at every redirect. A resolver only fetches: it sees each hop of a checked load as its own request with `Redirect = "manual"` and returns 3xx responses as they are. The Referrer Policy is applied to each request (`Referrer` on the request is already cut down); a host that fetches a document itself passes its headers to `ScriptingContext.ApplyResponseHeaders`. Mixed content is enforced by the engine: a secure page, and every frame inside one, fetches insecure images, audio and video over `https` and is refused other `http` and `ws` loads and frames; loopback counts as secure. Content Security Policy is enforced by the engine too: the fetch directives, `frame-src`, `frame-ancestors`, `form-action`, `base-uri`, `sandbox` and `upgrade-insecure-requests`, with violation events and reports. Not enforced yet:

- `style` attributes apply whatever `style-src` and `style-src-attr` say.
- A font of another origin is used without that server's permission (CORS) when its address has no font file extension, or when the host's resolver follows redirects itself. The page cannot read the file.
- `object-src`: a picture that an `object` or `embed` shows is held to `img-src` instead. They load nothing else.
- With OneRender layout, the renderer also asks for a frame's address as a picture. That request is held to `img-src` and the mixed content rules, not to `frame-src`, and what comes back is not shown as a document.
- In a OneApp window, policies start with the script environment: the style sheets and pictures of the first frame, and windows without scripts, are not held to them.

Request `mode`, `credentials`, `cache` and `referrer` are recorded on every request.

## Loads a host makes itself

The engine holds its own loads to the document's policies. A host that fetches for a document by itself (a preload scan, a renderer reading sheets, fonts and pictures) asks `ScriptingContext.CheckLoad` before the first request and again for every redirect. The answer is a refusal, or the URL to fetch (upgraded where Upgrade Insecure Requests or Mixed Content say so) and the referrer to send; violations are reported unless `LoadCheck.Report` is false. `LoadCheck.ByAddress` is for a renderer's reads, which name only an address: the nonce and referrer policy come from the `link` or `img` element that names it. `AllowsBaseUrl` answers `base-uri`, and `DecodeStyleSheet` turns a sheet's bytes into text as the document would. Before a top-level document exists, while its response is still arriving, `ResponseLoadPolicy` answers `CheckLoad` and `AllowsBaseUrl` from the response headers alone.

All documents of a page share the renderer's readers. While layout or the image decoder calls them, `ScriptingContext.Current` is the document asking, so ask that one: a frame's pictures and fonts follow the frame's policy.

## The resolver contract

`IResourceResolver.FetchAsync(ResourceRequest, CancellationToken)` and `ConnectWebSocketAsync(...)`. The shared request and response types grew compatibly; existing users (scripts, modules, styles, the embedded asset resolver, storage) are unchanged.

- `ResourceRequest` carries `Method`, `Headers`, `Body` (bytes) or `BodyStream` (a request body that streams; takes precedence), `Mode`, `Credentials`, `Redirect`, `Cache`, `Keepalive`, `Referrer`, `Integrity`, `InitiatorOrigin` and the `ResourceKind` (`Fetch`, `Xhr`, `EventSource`, …).
- `ResourceRequest.Destination` is Fetch's request destination (empty for `fetch()`, XHR and WebSockets, which `Sec-Fetch-Dest` writes as `empty`; `object` and `embed` do not load). `IsUserActivated` is true for a navigation the user's act started: the document that asked had transient activation, or the host navigated other than through history. A frame loading what its element names is not.
- `Redirect`: `follow` (default; the resolver follows and reports `FinalUrl`) or `manual` (return the redirect response unfollowed). **`fetch()`, XHR and `EventSource` send `manual` and the engine follows redirects itself**, so the redirect modes, method/body rewriting and the limit are the standard's. A resolver that follows anyway stays correct: the final URL it reports is recorded.
- `ResourceResponse` has `Status`, `StatusText`, `Headers`, `FinalUrl` and a streaming `Body`. The engine disposes it.
- **A document or worker that goes away** (navigated away from, frame removed, page closed, worker ended) ends what it has open (HTML "unloading document cleanup steps" and "destroy a document"; WebSockets "make disappear"). No event reaches the page.
  - A WebSocket still connecting is dropped. An open one gets what `send()` had queued and then `CloseAsync(1001, "")`, followed by `DisposeAsync`; a channel that does not take this within 10 seconds is disposed.
  - The `CancellationToken` given to `FetchAsync` is cancelled and response bodies are disposed. The engine stops waiting even when the resolver ignores this. `Keepalive` requests and navigations are left alone.
  - A document kept for going back to holds no connection. As seen in Chrome 156, a page with a socket or an event stream is kept: when it is shown again the socket fires `error` and `close` (1006, or the page's own code if it had called `close()`), and the `EventSource` reconnects with `Last-Event-ID` without firing `open` or `error`. Unlike Chrome, a page with a request under way is not kept, as that would leave the request open.
- **Keepalive requests** (`sendBeacon`, `fetch` with `keepalive`) reach the resolver from inside the call, so those made in `pagehide`, `visibilitychange` and `unload` go out; preflights and redirects follow from the host's thread after the document has gone or while it is kept. Their bodies together are limited to 64 KiB per document or worker until each request is answered (at the response headers; Chrome 156 counts until the body has ended).
- `IWebSocketChannel` gained default members `CloseCode` (`ushort?`) and `CloseReason`; `CloseAsync(1005, …)` means "no status".
- The default network implementation `NetworkResolver` (over `HttpClient` and `ClientWebSocket`) is opt-in: `new WebHost { Resolver = new NetworkResolver(options) }`. It keeps no cookies or cache, does not enforce CORS, decompresses gzip/deflate/brotli, and refuses what `Allow` refuses (redirect targets included).
- On Android, OneApp's platform HTTP handler does not support the synchronous `HttpClient.Send`; a resolver there has to use `SendAsync`.
- Threading: the engine calls the resolver from the loop thread; its tasks may complete anywhere. Response bodies are read on pool threads and handed back through the loop (next section).

## Resuming on the event loop

Stream and platform-object state is touched only on the loop thread, and `WebContext.Current` and the stream microtask queue are thread-static. A task that completes while a loop task is running under the loop's `SynchronizationContext` does **not** resume its awaiters inline: they run on a thread-pool thread, `ConfigureAwait(false)` or not. Code after such an await that touches streams, events or `WebContext.Current` races or loses work (this was the cause of a hanging `Response.Clone` and a corrupted event list).

The rule: after awaiting anything that can complete off the loop (a resolver call, a channel operation, a stream read), come back before touching engine state. The helpers, both on `WebContext`:

- `await context.SwitchToLoopAsync()` continues inside a networking task with the context entered.
- `await context.ReadOnLoop(reader)` reads one chunk from a `ReadableStreamDefaultReader` and continues in a loop task.

Both run the continuation from the queued task itself, so the code after them is a loop task. `FetchBody.ReadAllAsync`, the XHR body reader and the EventSource read loop use `ReadOnLoop`; every resolver and channel await is followed by `SwitchToLoopAsync`.

## Synchronous XHR

`open(…, false)` is allowed in a window and throws `InvalidAccessError` with a timeout, `withCredentials` or a `responseType` set (as Chrome does). The call clears the current `SynchronizationContext` for its duration and blocks the loop thread on the resolver; the fetch runs with `FetchController.Synchronous`, so it never queues loop tasks. See the class remarks of `XMLHttpRequest` for the event order of a synchronous send.

## Known gaps

- Generated `XMLHttpRequest` has no `timeout` attribute yet (a generator collision with the `ontimeout` handler); `TimeoutMilliseconds` stands in until the generator emits it.
- Not implemented: `Request`/`Response.textStream`, `Window.fetchLater`, XHR `send(Document)`, XML `responseXML`. `RequestInit.signal: null` cannot be told from an absent signal in C#.
- `ProgressEvent` and `MessageEvent` live in this area and are the ones other APIs (`postMessage`, `MessageChannel`) reuse.

## Tests

`tests/OneWebRuntime.Tests/Net`: in-memory resolver and socket on the real `HtmlEventLoop` with a manual synchronization context and manual clock (`NetHarness`); `LoopbackTests` run the default `NetworkResolver` against an in-process `HttpListener` server (fetch, XHR, WebSocket); `NetOrderTests` compare a scripted event order with Chrome (`testdata/oracle/net-order`, see `docs/oracle-traces.md`).

## WPT files runnable without the WPT server

The suites for this area (`fetch/api`, `xhr`, `websockets`, `eventsource` at the pinned revision) are mostly server-backed. A scan of the window tests (not a run; the JS bindings and a WPT server resolver are not in yet) puts them in two groups:

| Directory | No server handler needed | Needs a handler |
|---|---|---|
| `fetch/api` | 57 | 130 |
| `xhr` | 109 | 225 |
| `websockets` | 8 | 206 |
| `eventsource` | 15 | 50 |

The first group (listed in `tests/wpt/net-in-process.txt`) runs on the in-memory resolver as soon as the bindings exist: headers, request/response construction and consumption, `data:`/`blob:`/`about:` fetches, XHR state machines and the constructor/readyState/url checks of WebSocket and EventSource. The second group needs an in-process server that implements the handlers the tests call. By number of references the first ones to write are `message.py` (45), `redirect.py` (41), `inspect-headers.py` (29), `trickle.py` (20), `content.py` (19), the stash handlers (`stash-take`, `stash-put`, `clean-stash`; 37), `preflight.py` (15, only meaningful once CORS is enforced), `status.py` (13) and `delay.py` (13). Cookie, CORS-preflight, service-worker and `.sub.` tests belong to the website tier.

## Where this differs from the standard (observed in Chrome)

Recorded in `testdata/oracle/net-order/chrome.expected.json` (Chrome for Testing 156.0.8078.47, scenarios in `index.html`); `NetOrderTests` compares our event order with it event by event, and the two agree.

- XHR fires `progress` for each received chunk and not again at the end of the body, so a one-chunk response gives `readystatechange(3)`, `progress`, `readystatechange(4)`, `load`, `loadend`, and an empty or 404-without-body response gives no `progress` at all. The standard fires one more `progress` before `load`.
- `abort()` on a request that had no body also fires `abort` and `loadend` at `xhr.upload`. Network errors do not (the standard's upload-complete rule), and neither do timeouts.
- A `data:` URL's media type is serialized with lowercased parameter values.
