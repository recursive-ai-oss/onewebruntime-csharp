using System;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneWebRuntime.Encoding;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Files;

/// <summary>Behaviour of <c>FileReader</c> (File API §6): the read operation as a series of tasks on the file reading task source.</summary>
public partial class FileReader
{
    private ushort _readyState = Empty;
    private Union<string, Memory<byte>>? _result;
    private Dom.DOMException? _error;
    private long _generation;

    /// <summary>Creates a reader (File API §6.2 constructor). Written by hand because the generated surface has no public constructor for this type.</summary>
    public FileReader()
        : this(default(InheritanceToken))
    {
    }

    /// <summary>A hook that sees every event the reader fires, with its loaded and total byte counts, before it is dispatched (for tests and tracing).</summary>
    internal Action<string, ulong, ulong>? EventSink { get; set; }

    /// <summary>The state: <see cref="Empty"/>, <see cref="Loading"/> or <see cref="Done"/>.</summary>
    public virtual partial ushort ReadyState => _readyState;

    /// <summary>The result of the last successful read, or null.</summary>
    public virtual partial Union<string, Memory<byte>>? Result => _result;

    /// <summary>The error of the last failed read, or null.</summary>
    public virtual partial Dom.DOMException? Error => _error;

    /// <summary>Reads the blob as an ArrayBuffer.</summary>
    public virtual partial void ReadAsArrayBuffer(Blob blob) => ReadOperation(blob, bytes => new Union<string, Memory<byte>>((Memory<byte>)bytes.ToArray()));

    /// <summary>Reads the blob as a string with one code unit per byte.</summary>
    public virtual partial void ReadAsBinaryString(Blob blob) => ReadOperation(blob, bytes =>
        new Union<string, Memory<byte>>(string.Create(bytes.Length, bytes, static (span, b) =>
        {
            ReadOnlySpan<byte> src = b.Span;
            for (int i = 0; i < span.Length; i++)
            {
                span[i] = (char)src[i];
            }
        })));

    /// <summary>Reads the blob as text: the named encoding, a BOM overriding it, UTF-8 when the label is missing or unknown.</summary>
    public virtual partial void ReadAsText(Blob blob, string? encoding)
    {
        WebEncoding fallback = (encoding is null ? null : WebEncoding.ForLabel(encoding)) ?? WebEncoding.Utf8;
        ReadOperation(blob, bytes => new Union<string, Memory<byte>>(WebEncoding.DecodeWithSniffing(bytes.Span, fallback)));
    }

    /// <summary>Reads the blob as a <c>data:</c> URL.</summary>
    public virtual partial void ReadAsDataURL(Blob blob) => ReadOperation(blob, bytes =>
    {
        string type = blob.Type.Length == 0 ? "application/octet-stream" : blob.Type;
        return new Union<string, Memory<byte>>("data:" + type + ";base64," + Base64.Encode(bytes.Span));
    });

    /// <summary>Aborts a read in progress (§6.4.? <c>abort()</c>): fires <c>abort</c> and <c>loadend</c>; does nothing when no read is running.</summary>
    // The generator names the method Abort_ because the event is named Abort.
#pragma warning disable CA1707
    public virtual partial void Abort_()
#pragma warning restore CA1707
    {
        if (_readyState != Loading)
        {
            if (_readyState == Done)
            {
                _result = null;
            }

            return;
        }

        _generation++;
        _readyState = Done;
        _result = null;
        Fire("abort", 0, 0);
        Fire("loadend", 0, 0);
    }

    private void ReadOperation(Blob blob, Func<BlobBytes, Union<string, Memory<byte>>> convert)
    {
        if (_readyState == Loading)
        {
            throw new WebApiException(WebErrorKind.DomException, "FileReader: a read is already in progress", "InvalidStateError");
        }

        _readyState = Loading;
        _result = null;
        _error = null;
        long generation = ++_generation;
        BlobBytes bytes = blob.Bytes_;
        ulong total = (ulong)bytes.Length;
        WebContext context = WebContext.Current;

        void Step(Action action) => context.QueueTask(TaskSource.FileReading, () =>
        {
            if (generation == _generation)
            {
                action();
            }
        });

        Step(() =>
        {
            Fire("loadstart", 0, total);
            Step(() =>
            {
                if (total > 0)
                {
                    Fire("progress", total, total);
                }

                Step(() =>
                {
                    _readyState = Done;
                    _result = convert(bytes);
                    Fire("load", total, total);
                    if (_readyState != Loading)
                    {
                        Fire("loadend", total, total);
                    }
                });
            });
        });
    }

    private void Fire(string type, ulong loaded, ulong total)
    {
        if (EventSink is not null)
        {
            EventSink(type, loaded, total);
            return;
        }

        DispatchEvent(new Fetch.ProgressEvent(type, new Fetch.ProgressEventInit { LengthComputable = true, Loaded = loaded, Total = total }));
    }
}
