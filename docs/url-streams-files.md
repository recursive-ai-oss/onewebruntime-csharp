# URL, Encoding, Streams, File API, FormData, base64 and structuredClone

Behaviour behind the generated surface of the `Url`, `Encoding`, `Streams` and `Files` groups. Hand-written partials implement what the generator declares; this page lists the internal entry points other code uses, the data the code embeds, how errors and threading work, and the deviations from the specifications.

## Entry points

- **URL Standard.** `UrlParser.Parse(input, baseUrl)` is the basic URL parser and returns a `UrlRecord` or `null` (failure); `UrlParser.BasicParse` takes a state override for the setters. `URL.ParseRecord` is the internal call for code that needs a record rather than a `URL` object (script loading, the resolver). Host parsing (`HostParser`: IPv4, IPv6, opaque hosts), `Idna` (UTS #46 processing), `Nfc`, `Punycode`, `FormUrlEncoded` and `PercentEncoding` sit beside it. Web IDL `URL` and `URLSearchParams` are thin partials over `UrlObject` and `UrlSearchParamsData`; the query list and the URL stay linked as the standard requires.
- **Streams Standard.** `ReadableStream`, `WritableStream`, `TransformStream`, readers and writers, byte streams with BYOB readers, `tee`, `pipeTo`/`pipeThrough` and the queuing strategies follow the standard's abstract operations by name. Algorithms are written against `StreamPromise`, whose reactions run as microtasks in the standard's order. `StreamAdapters.FromStream(Stream)` makes a byte stream from a .NET stream and `StreamAdapters.ToStream(ReadableStream)` the reverse (public; used by Blob, fetch bodies and the text streams).
- **Encoding Standard.** `WebEncoding.ForLabel` resolves labels; every decoder in the standard is implemented (the legacy ones from `Data/encoding-indexes.bin`). `TextEncoder` and `TextEncoderStream` encode UTF-8 only, as the standard requires. `TextDecoder`, `TextDecoderStream` implement BOM handling, `fatal`, `ignoreBOM` and `stream`.
- **File API.** `Blob` shares one immutable byte array between slices (`BlobBytes`). `File`, `FileList`, `FileReader` (events fire as tasks on the file reading task source), `Blob.stream()` (a byte stream over the bytes) and `Blob.textStream()` (that stream piped through a UTF-8 `TextDecoderStream`). Blob URLs: `BlobUrlStore` is the settings object's store, `BlobUrlResolver` wraps the host's `IResourceResolver` and answers `blob:` requests from the store, so fetch and script loading reach blob URLs through the same seam as the network.
- **`atob`/`btoa`** are `Base64.Atob`/`Base64.Btoa` (forgiving-base64 decode); `Window` and `WorkerGlobalScope` expose them.
- **`FormData`** (XHR Standard §5): entry list, `append`/`set`/`get`/`getAll`/`has`/`delete`, iteration. The `form` constructor argument waits for the HTML forms work and throws `PlatformMemberNotImplementedException`.
- **`WebContext`** is the per-document state these APIs reach for: the event loop (tasks, microtasks), the blob URL store and the host resolver. The stores of one host see each other's URLs where the storage keys match, so a `blob:` URL belongs to the origin that made it, until the document or worker that made it is gone. Without a loop (plain C# use) stream reactions drain when the outermost public call returns.

## structuredClone

`StructuredClone.Serialize`/`Deserialize`/`Clone` implement StructuredSerializeWithTransfer and StructuredDeserialize over C# values: primitives, `BigInteger`, dates, byte arrays (ArrayBuffer), lists, dictionaries, sets, Blob, File, FileList; cycles and shared references keep their shape, nesting is bounded (`MaxDepth`), anything else is a `DataCloneError`.

**One format for script values** (decision): when a document has script, script values go through the script engine's own structured serialization (`SerializedValue`, a versioned byte encoding that is also what IndexedDB stores), not through a second encoding of ours. The two meet in two places:

- A C# graph that contains a script object: `IForeignCloneHost` hands the object to the engine's `Serialize` and stores the resulting `SerializedValue` inside our `SerializedForeign` record; `Deserialize` reverses it.
- A script graph that contains one of our platform objects: the bindings implement the engine's `IStructuredCloneHost` and call `FileCloneState.Serialize`/`Deserialize` for Blob, File and FileList. `FileCloneState` is the tag and payload layout (documented in its remarks, bounded reads, damaged data is a `DataCloneError`), so the same bytes work in `postMessage` and in IndexedDB.

Our record tree stays the in-memory form for C#-only values, where no engine exists to produce bytes. It is never persisted.

**Detaching.** A .NET array cannot be detached. `ByteView` (the internal view type of byte streams) carries `IsDetached`: `ReadableByteStreamController.enqueue` and the BYOB `read` transfer the view's buffer as the Streams Standard says (TransferArrayBuffer), and afterwards the view reads as empty and any stream refuses it. A raw `byte[]` a caller passes is not changed. Script `ArrayBuffer`s are detached by the engine once the bindings route them.

## Errors

Behaviour code raises the platform's own exception types through `WebErrors`: a script `TypeError` is an `ArgumentException`, a `RangeError` an `ArgumentOutOfRangeException`, a `DOMException` `Dom.DomException`. `WebErrors.Dom` is the one place that constructs the DOM exception, so the public exception type changes there. Rejected stream promises carry the reason in `StreamRejectedException` when the reason is not an exception.

## Threading

`StreamAdapters.ToStream` reads hop to the loop (`WebContext.SwitchToLoopAsync` and `LoopTask`) before they touch the reader, because `Stream.CopyToAsync` and a task completing under the loop's synchronization context resume on pool threads. A `WebContext` without an event loop posts its tasks to the synchronization context that was current when it was created, not to whichever thread queues them.

Stream, reader and writer objects are event-loop-thread objects, like the DOM. Two readers over one stream (a `tee`) must continue on the same thread; a test that awaits two readers on the default scheduler would race (`tests/.../EventLoopThread.cs` runs such a test on one loop thread). `Blob`, `File` and the serialized records are immutable and can be shared across threads.

## Embedded data

`src/RecursiveAI.OneWebRuntime/Data/unicode-idna.bin` and `encoding-indexes.bin` are generated by `tools/data/gen-data.py` from files `tools/data/fetch-data.sh` downloads. `tools/data/manifest.json` records every source URL, licence and SHA-256 and the hashes of the outputs; the generator reproduces the committed files byte for byte. To update: run `fetch-data.sh <dir>`, `gen-data.py <dir> src/RecursiveAI.OneWebRuntime/Data`, refresh the manifest and rerun the URL tests against the web-platform-tests `url/resources` data. The runtime's own IDNA and normalization are not used: they depend on the host's globalization mode and Unicode version.

## Deviations and observations

- `FileReader.readAsDataURL` of a blob with no type uses `application/octet-stream`; observed in Chrome 156 (empty-type Blob and File both give `data:application/octet-stream;base64,…`; a type is lower-cased).
- Chrome serializes the media type of a `data:` URL fetched into a Blob with its parameters lower-cased (`data:text/plain;charset=US-ASCII,hi` gives `text/plain;charset=us-ascii`) and uses `text/plain;charset=us-ascii` when the URL has none; the fetch unit owns that path.
- BYOB views accept `byte[]`, `Memory<byte>` over an array and `ByteView`; the element size is 1 unless a `ByteView` says otherwise.
- Legacy encoders other than UTF-8 do not exist, as in the standard.
- `URL.createObjectURL` is not generated (its IDL overload takes `MediaSource`); `URL.CreateObjectURL(Blob)` is hand-written.

## Tests

`tests/OneWebRuntime.Tests`: `UrlTests` (the web-platform-tests `urltestdata`, `setters_tests` and `toascii` data when `ONEWEBRUNTIME_WPT` points at a checkout), `StreamsTests`, `EncodingAndFilesTests`. `fuzz/OneWebRuntime.Fuzz` has the URL parser targets.
