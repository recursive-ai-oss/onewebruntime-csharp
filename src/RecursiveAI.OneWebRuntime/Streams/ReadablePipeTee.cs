using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Streams;

public partial class ReadableStream
{
    /// <summary>ReadableStreamDefaultTee (§4.2): two branches over one reader.</summary>
    internal static IReadOnlyList<ReadableStream> TeeDefault(ReadableStream stream, bool cloneForBranch2)
    {
        ReadableStreamDefaultReader reader = new(stream);
        bool reading = false;
        bool readAgain = false;
        bool canceled1 = false;
        bool canceled2 = false;
        object? reason1 = null;
        object? reason2 = null;
        ReadableStream branch1 = null!;
        ReadableStream branch2 = null!;
        StreamPromise cancelPromise = StreamPromise.Create();
        Func<StreamPromise>? pull = null;

        pull = () =>
        {
            if (reading)
            {
                readAgain = true;
                return StreamPromise.Resolved();
            }

            reading = true;
            ReadRequest request = new(
                chunk => Microtasks.Enqueue(() =>
                {
                    readAgain = false;
                    object? chunk1 = chunk;
                    object? chunk2 = chunk;
                    if (!canceled2 && cloneForBranch2)
                    {
                        // Cloning for branch 2 is only requested by body streams, which use the structured clone of the HTML Standard.
                        try
                        {
                            chunk2 = Html.StructuredClone.Clone(chunk);
                        }
                        catch (Exception e)
                        {
                            ReadableStreamDefaultController.ErrorController((ReadableStreamDefaultController)branch1.Controller!, e);
                            ReadableStreamDefaultController.ErrorController((ReadableStreamDefaultController)branch2.Controller!, e);
                            cancelPromise.Resolve(CancelStream(stream, e));
                            return;
                        }
                    }

                    if (!canceled1)
                    {
                        ReadableStreamDefaultController.Enqueue((ReadableStreamDefaultController)branch1.Controller!, chunk1);
                    }

                    if (!canceled2)
                    {
                        ReadableStreamDefaultController.Enqueue((ReadableStreamDefaultController)branch2.Controller!, chunk2);
                    }

                    reading = false;
                    if (readAgain)
                    {
                        pull!();
                    }
                }),
                () =>
                {
                    reading = false;
                    if (!canceled1)
                    {
                        ReadableStreamDefaultController.Close((ReadableStreamDefaultController)branch1.Controller!);
                    }

                    if (!canceled2)
                    {
                        ReadableStreamDefaultController.Close((ReadableStreamDefaultController)branch2.Controller!);
                    }

                    if (!canceled1 || !canceled2)
                    {
                        cancelPromise.Resolve(null);
                    }
                },
                _ => reading = false);
            ReadableStreamDefaultReader.ReaderRead(reader, request);
            return StreamPromise.Resolved();
        };

        branch1 = Create(
            static () => null,
            () => pull!(),
            reason =>
            {
                canceled1 = true;
                reason1 = reason;
                if (canceled2)
                {
                    cancelPromise.Resolve(CancelStream(stream, new object?[] { reason1, reason2 }));
                }

                return cancelPromise;
            });
        branch2 = Create(
            static () => null,
            () => pull!(),
            reason =>
            {
                canceled2 = true;
                reason2 = reason;
                if (canceled1)
                {
                    cancelPromise.Resolve(CancelStream(stream, new object?[] { reason1, reason2 }));
                }

                return cancelPromise;
            });
        reader.ClosedPromise.UponRejection(r =>
        {
            ReadableStreamDefaultController.ErrorController((ReadableStreamDefaultController)branch1.Controller!, r);
            ReadableStreamDefaultController.ErrorController((ReadableStreamDefaultController)branch2.Controller!, r);
            if (!canceled1 || !canceled2)
            {
                cancelPromise.Resolve(null);
            }
        });
        return [branch1, branch2];
    }

    /// <summary>ReadableByteStreamTee (§4.2): two byte-stream branches that can serve BYOB reads.</summary>
    internal static IReadOnlyList<ReadableStream> TeeByte(ReadableStream stream)
    {
        object reader = new ReadableStreamDefaultReader(stream);
        bool reading = false;
        bool readAgainForBranch1 = false;
        bool readAgainForBranch2 = false;
        bool canceled1 = false;
        bool canceled2 = false;
        object? reason1 = null;
        object? reason2 = null;
        ReadableStream branch1 = null!;
        ReadableStream branch2 = null!;
        StreamPromise cancelPromise = StreamPromise.Create();
        Func<StreamPromise>? pull1 = null;
        Func<StreamPromise>? pull2 = null;

        ReadableByteStreamController C1() => (ReadableByteStreamController)branch1.Controller!;
        ReadableByteStreamController C2() => (ReadableByteStreamController)branch2.Controller!;
        StreamPromise ReaderClosed(object r) => r is ReadableStreamDefaultReader d ? d.ClosedPromise : ((ReadableStreamBYOBReader)r).ClosedPromise;

        void ForwardReaderError(object thisReader) => ReaderClosed(thisReader).UponRejection(r =>
        {
            if (!ReferenceEquals(thisReader, reader))
            {
                return;
            }

            ReadableByteStreamController.ErrorController(C1(), r);
            ReadableByteStreamController.ErrorController(C2(), r);
            if (!canceled1 || !canceled2)
            {
                cancelPromise.Resolve(null);
            }
        });

        static ByteView CloneAsUint8Array(ByteView v)
        {
            byte[] copy = new byte[v.ByteLength];
            Array.Copy(v.Buffer, v.ByteOffset, copy, 0, v.ByteLength);
            return new ByteView(copy, 0, copy.Length);
        }

        static void ReleaseReaderOf(object r)
        {
            if (r is ReadableStreamDefaultReader d)
            {
                d.ReleaseLock();
            }
            else
            {
                ((ReadableStreamBYOBReader)r).ReleaseLock();
            }
        }

        void PullWithDefaultReader()
        {
            if (reader is ReadableStreamBYOBReader)
            {
                ReleaseReaderOf(reader);
                reader = new ReadableStreamDefaultReader(stream);
                ForwardReaderError(reader);
            }

            ReadRequest request = new(
                chunk => Microtasks.Enqueue(() =>
                {
                    readAgainForBranch1 = false;
                    readAgainForBranch2 = false;
                    ByteView chunk1 = (ByteView)chunk!;
                    ByteView chunk2 = chunk1;
                    if (!canceled1 && !canceled2)
                    {
                        chunk2 = CloneAsUint8Array(chunk1);
                    }

                    if (!canceled1)
                    {
                        ReadableByteStreamController.Enqueue(C1(), chunk1);
                    }

                    if (!canceled2)
                    {
                        ReadableByteStreamController.Enqueue(C2(), chunk2);
                    }

                    reading = false;
                    if (readAgainForBranch1)
                    {
                        pull1!();
                    }
                    else if (readAgainForBranch2)
                    {
                        pull2!();
                    }
                }),
                () =>
                {
                    reading = false;
                    if (!canceled1)
                    {
                        ReadableByteStreamController.Close(C1());
                    }

                    if (!canceled2)
                    {
                        ReadableByteStreamController.Close(C2());
                    }

                    if (C1().ByobRequest is not null)
                    {
                        ReadableByteStreamController.Respond(C1(), 0);
                    }

                    if (C2().ByobRequest is not null)
                    {
                        ReadableByteStreamController.Respond(C2(), 0);
                    }

                    if (!canceled1 || !canceled2)
                    {
                        cancelPromise.Resolve(null);
                    }
                },
                _ => reading = false);
            ReadableStreamDefaultReader.ReaderRead((ReadableStreamDefaultReader)reader, request);
        }

        void PullWithBYOBReader(ByteView view, bool forBranch2)
        {
            if (reader is ReadableStreamDefaultReader)
            {
                ReleaseReaderOf(reader);
                reader = new ReadableStreamBYOBReader(stream);
                ForwardReaderError(reader);
            }

            ReadableByteStreamController byobCtrl = forBranch2 ? C2() : C1();
            ReadableByteStreamController otherCtrl = forBranch2 ? C1() : C2();
            ReadIntoRequest request = new(
                chunk => Microtasks.Enqueue(() =>
                {
                    readAgainForBranch1 = false;
                    readAgainForBranch2 = false;
                    bool byobCanceled = forBranch2 ? canceled2 : canceled1;
                    bool otherCanceled = forBranch2 ? canceled1 : canceled2;
                    ByteView filled = (ByteView)chunk!;
                    if (!otherCanceled)
                    {
                        ByteView cloned = CloneAsUint8Array(filled);
                        if (!byobCanceled)
                        {
                            ReadableByteStreamController.RespondWithNewView(byobCtrl, filled);
                        }

                        ReadableByteStreamController.Enqueue(otherCtrl, cloned);
                    }
                    else if (!byobCanceled)
                    {
                        ReadableByteStreamController.RespondWithNewView(byobCtrl, filled);
                    }

                    reading = false;
                    if (readAgainForBranch1)
                    {
                        pull1!();
                    }
                    else if (readAgainForBranch2)
                    {
                        pull2!();
                    }
                }),
                chunk =>
                {
                    reading = false;
                    bool byobCanceled = forBranch2 ? canceled2 : canceled1;
                    bool otherCanceled = forBranch2 ? canceled1 : canceled2;
                    if (!byobCanceled)
                    {
                        ReadableByteStreamController.Close(byobCtrl);
                    }

                    if (!otherCanceled)
                    {
                        ReadableByteStreamController.Close(otherCtrl);
                    }

                    if (chunk is ByteView v)
                    {
                        if (!byobCanceled)
                        {
                            ReadableByteStreamController.RespondWithNewView(byobCtrl, v);
                        }

                        if (!otherCanceled && otherCtrl.PendingPullIntos.Count > 0)
                        {
                            ReadableByteStreamController.Respond(otherCtrl, 0);
                        }
                    }

                    if (!byobCanceled || !otherCanceled)
                    {
                        cancelPromise.Resolve(null);
                    }
                },
                _ => reading = false);
            ReadableStreamBYOBReader.ReaderRead((ReadableStreamBYOBReader)reader, view, 1, request);
        }

        pull1 = () =>
        {
            if (reading)
            {
                readAgainForBranch1 = true;
                return StreamPromise.Resolved();
            }

            reading = true;
            ReadableStreamBYOBRequest? byob = C1().ByobRequest;
            if (byob is null)
            {
                PullWithDefaultReader();
            }
            else
            {
                PullWithBYOBReader(ByteView.From(byob.View, "ReadableStream.Tee"), false);
            }

            return StreamPromise.Resolved();
        };
        pull2 = () =>
        {
            if (reading)
            {
                readAgainForBranch2 = true;
                return StreamPromise.Resolved();
            }

            reading = true;
            ReadableStreamBYOBRequest? byob = C2().ByobRequest;
            if (byob is null)
            {
                PullWithDefaultReader();
            }
            else
            {
                PullWithBYOBReader(ByteView.From(byob.View, "ReadableStream.Tee"), true);
            }

            return StreamPromise.Resolved();
        };
        branch1 = CreateByte(
            static () => null,
            () => pull1!(),
            reason =>
            {
                canceled1 = true;
                reason1 = reason;
                if (canceled2)
                {
                    cancelPromise.Resolve(CancelStream(stream, new object?[] { reason1, reason2 }));
                }

                return cancelPromise;
            });
        branch2 = CreateByte(
            static () => null,
            () => pull2!(),
            reason =>
            {
                canceled2 = true;
                reason2 = reason;
                if (canceled1)
                {
                    cancelPromise.Resolve(CancelStream(stream, new object?[] { reason1, reason2 }));
                }

                return cancelPromise;
            });
        ForwardReaderError(reader);
        return [branch1, branch2];
    }

    /// <summary>ReadableStreamPipeTo (§4.2): pipes with the shutdown rules of the specification.</summary>
    internal static StreamPromise PipeTo(ReadableStream source, WritableStream dest, bool preventClose, bool preventAbort, bool preventCancel, AbortSignal? signal)
    {
        ReadableStreamDefaultReader reader = new(source);
        WritableStreamDefaultWriter writer = new(dest);
        source.Disturbed = true;
        bool shuttingDown = false;
        StreamPromise promise = StreamPromise.Create();
        StreamPromise? currentWrite = StreamPromise.Resolved();
        Action? removeAbort = null;

        void Finalize(bool isError, object? error)
        {
            writer.ReleaseLock();
            reader.ReleaseLock();
            removeAbort?.Invoke();
            if (isError)
            {
                promise.Reject(error);
            }
            else
            {
                promise.Resolve(null);
            }
        }

        StreamPromise WaitForWritesToFinish()
        {
            StreamPromise oldCurrentWrite = currentWrite!;
            return oldCurrentWrite.Then(
                _ => ReferenceEquals(oldCurrentWrite, currentWrite) ? null : WaitForWritesToFinish(),
                _ => ReferenceEquals(oldCurrentWrite, currentWrite) ? null : WaitForWritesToFinish());
        }

        void ShutdownWithAction(Func<StreamPromise> action, bool isError, object? originalError)
        {
            if (shuttingDown)
            {
                return;
            }

            shuttingDown = true;
            void Perform()
            {
                StreamPromise actionPromise = action();
                actionPromise.UponFulfillment(_ => Finalize(isError, originalError));
                actionPromise.UponRejection(newError => Finalize(true, newError));
            }

            if (dest.State == WritableState.Writable && !WritableStream.CloseQueuedOrInFlight(dest))
            {
                WaitForWritesToFinish().UponFulfillment(_ => Perform());
            }
            else
            {
                Perform();
            }
        }

        void Shutdown(bool isError, object? error)
        {
            if (shuttingDown)
            {
                return;
            }

            shuttingDown = true;
            if (dest.State == WritableState.Writable && !WritableStream.CloseQueuedOrInFlight(dest))
            {
                WaitForWritesToFinish().UponFulfillment(_ => Finalize(isError, error));
            }
            else
            {
                Finalize(isError, error);
            }
        }

        if (signal is not null)
        {
            void AbortAlgorithm()
            {
                object? error = signal.Reason;
                List<Func<StreamPromise>> actions = [];
                if (!preventAbort)
                {
                    actions.Add(() => dest.State == WritableState.Writable ? WritableStream.AbortStream(dest, error) : StreamPromise.Resolved());
                }

                if (!preventCancel)
                {
                    actions.Add(() => source.State == ReadableState.Readable ? CancelStream(source, error) : StreamPromise.Resolved());
                }

                ShutdownWithAction(
                    () =>
                    {
                        StreamPromise all = StreamPromise.Create();
                        int remaining = actions.Count;
                        if (remaining == 0)
                        {
                            all.Resolve(null);
                        }

                        foreach (Func<StreamPromise> a in actions)
                        {
                            StreamPromise p = a();
                            p.UponFulfillment(_ =>
                            {
                                if (--remaining == 0)
                                {
                                    all.Resolve(null);
                                }
                            });
                            p.UponRejection(e => all.Reject(e));
                        }

                        return all;
                    },
                    true,
                    error);
            }

            if (signal.Aborted)
            {
                AbortAlgorithm();
                return promise;
            }

            Action<Event> handler = _ => AbortAlgorithm();
            signal.AbortEvent += handler;
            removeAbort = () => signal.AbortEvent -= handler;
        }

        // Errors propagate forward and backward, and closing propagates forward and backward (§4.2 pipeTo "shutdown" rules).
        void ShutdownForSourceError()
        {
            if (!preventAbort)
            {
                ShutdownWithAction(() => WritableStream.AbortStream(dest, source.StoredError), true, source.StoredError);
            }
            else
            {
                Shutdown(true, source.StoredError);
            }
        }

        void ShutdownForDestError()
        {
            if (!preventCancel)
            {
                ShutdownWithAction(() => CancelStream(source, dest.StoredError), true, dest.StoredError);
            }
            else
            {
                Shutdown(true, dest.StoredError);
            }
        }

        void ShutdownForSourceClose()
        {
            if (!preventClose)
            {
                ShutdownWithAction(() => WritableStreamDefaultWriter.CloseWithErrorPropagation(writer), false, null);
            }
            else
            {
                Shutdown(false, null);
            }
        }

        if (source.State == ReadableState.Errored)
        {
            ShutdownForSourceError();
        }
        else if (dest.State == WritableState.Errored)
        {
            ShutdownForDestError();
        }
        else if (source.State == ReadableState.Closed)
        {
            ShutdownForSourceClose();
        }
        else if (WritableStream.CloseQueuedOrInFlight(dest) || dest.State == WritableState.Closed)
        {
            WebApiException destClosed = StreamOps.TypeError("the destination stream closed before the source finished");
            if (!preventCancel)
            {
                ShutdownWithAction(() => CancelStream(source, destClosed), true, destClosed);
            }
            else
            {
                Shutdown(true, destClosed);
            }
        }

        reader.ClosedPromise.UponRejection(_ => ShutdownForSourceError());
        reader.ClosedPromise.UponFulfillment(_ => ShutdownForSourceClose());
        writer.ClosedPromise.UponRejection(_ => ShutdownForDestError());
        writer.ClosedPromise.UponFulfillment(_ =>
        {
            WebApiException destClosed = StreamOps.TypeError("the destination stream closed before the source finished");
            if (!preventCancel)
            {
                ShutdownWithAction(() => CancelStream(source, destClosed), true, destClosed);
            }
            else
            {
                Shutdown(true, destClosed);
            }
        });

        void Loop()
        {
            if (shuttingDown)
            {
                return;
            }

            writer.ReadyPromise.React(
                _ =>
                {
                    if (shuttingDown)
                    {
                        return;
                    }

                    ReadRequest request = new(
                        chunk =>
                        {
                            currentWrite = WritableStreamDefaultWriter.WriteChunk(writer, chunk);
                            currentWrite.MarkAsHandled();
                            Loop();
                        },
                        () => { },
                        _ => { });
                    ReadableStreamDefaultReader.ReaderRead(reader, request);
                },
                _ => { });
        }

        Loop();
        return promise;
    }
}
