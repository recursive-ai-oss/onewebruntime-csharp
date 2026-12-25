using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The window-level members beyond timers and storage: <c>location</c>, <c>history</c>, <c>origin</c>, <c>postMessage</c> (HTML §7.2, §7.5, §9.3).</summary>
public partial class Window
{
    private Location? _location;
    private History? _history;
    private Timing.Performance? _performance;
    private Crypto.Crypto? _crypto;

    // The window object is the document's global event target: listeners added to it are the ones the loop and the document's event paths see.
    internal override HostEventTarget CreateHostTarget() => _scripting?.GlobalEventTarget ?? base.CreateHostTarget();

    /// <summary><c>window.location</c>: the document's URL.</summary>
    public virtual partial Location Location => _location ??= new Location(Scripting);

    /// <summary><c>window.history</c>: the same-document session history.</summary>
    public virtual partial History History => _history ??= new History(Scripting);

    /// <summary>Implements <c>navigation</c> (HTML, the navigation API). Event-loop thread only.</summary>
    public virtual partial Navigation Navigation => Scripting.NavigationApi ??= new Navigation(Scripting);

    /// <summary><c>window.performance</c> (High Resolution Time §5): the clock and the user timing buffer.</summary>
    public virtual partial Timing.Performance Performance => _performance ??= new Timing.Performance(Scripting);

    /// <summary><c>window.crypto</c> (Web Cryptography API §10): random values, UUIDs and <c>subtle</c>.</summary>
    public virtual partial Crypto.Crypto Crypto => _crypto ??= new Crypto.Crypto(Scripting);

    /// <summary><c>window.origin</c>: the serialized origin of the document's URL, <c>null</c> when it is opaque.</summary>
    public virtual partial string Origin => Scripting.OriginString;

    /// <summary><c>window.isSecureContext</c>: always true; a document the host loads is trusted (HTML §2.1.1 treats the host's own pages as secure).</summary>
    public virtual partial bool IsSecureContext => true;

    /// <summary><c>window.crossOriginIsolated</c>: false for now; cross-origin isolation belongs to the website tier.</summary>
    public virtual partial bool CrossOriginIsolated => Scripting.CrossOriginIsolated;

    /// <summary>
    /// <c>window.postMessage(message, targetOrigin, transfer)</c> (HTML §9.3.3): clones <paramref name="message"/> and queues a
    /// <c>message</c> event at this window in a posted-message task of its loop. The event's <c>origin</c> is the origin of the
    /// environment that is running (<see cref="ScriptingContext.Current"/>), or this window's own when none is.
    /// </summary>
    /// <param name="message">The value to clone.</param>
    /// <param name="targetOrigin"><c>*</c> for any, <c>/</c> for the sender's origin, or a URL whose origin must equal this window's.</param>
    /// <param name="transfer">Objects to move instead of copy: <see cref="MessagePort"/>s and byte arrays.</param>
    /// <exception cref="DomException"><c>SyntaxError</c> when <paramref name="targetOrigin"/> is not <c>*</c>, <c>/</c> or a URL; <c>DataCloneError</c> when the value or transfer list cannot be cloned.</exception>
    public virtual partial void PostMessage(object? message, string targetOrigin, IReadOnlyList<object> transfer)
    {
        ArgumentNullException.ThrowIfNull(targetOrigin);
        ArgumentNullException.ThrowIfNull(transfer);
        ScriptingContext incumbent = ScriptingContext.Current ?? Scripting;
        string senderOrigin = incumbent.OriginString;
        string senderKey = incumbent.StorageKey;
        string? required;
        if (targetOrigin == "*")
        {
            required = null;
        }
        else if (targetOrigin == "/")
        {
            // An opaque origin equals only itself.
            required = senderOrigin == "null" && !OriginAccess.SameOrigin(incumbent, Scripting) ? "none" : senderOrigin;
        }
        else
        {
            UrlRecord? parsed = UrlParser.Parse(targetOrigin, null);
            if (parsed is null)
            {
                throw WebErrors.Dom("Failed to execute 'postMessage' on 'Window': Invalid target origin '" + targetOrigin + "' in a call to 'postMessage'.", "SyntaxError");
            }

            required = parsed.SerializeOrigin();
        }

        SerializedMessage serialized = incumbent.Messaging.Serialize(message, transfer);
        ScriptingContext target = Scripting;
        // HTML "window post message steps": source is the sender's window. Another environment's window cannot be handed over as it is.
        Union<Window, MessagePort>? source = null;
        if (ReferenceEquals(incumbent, target) || incumbent.Navigable is not null)
        {
            source = incumbent.WindowObject;
        }

        target.Loop.QueueTask(TaskSource.PostedMessage, () =>
        {
            if (required is not null && required != target.OriginString)
            {
                return;
            }

            Event ev;
            try
            {
                object? data = target.Messaging.Deserialize(serialized, out IReadOnlyList<MessagePort> ports);
                ev = new MessageEvent("message", new MessageEventInit { Data = data, Origin = senderOrigin, Source = source, Ports = ports }) { SenderOriginKey = senderKey }.Trust();
            }
            catch (Exception e) when (e is DomException or InvalidOperationException)
            {
                ev = new MessageEvent("messageerror", new MessageEventInit { Origin = senderOrigin, Source = source }).Trust();
            }

            target.WindowObject.DispatchEventReportingErrors(ev, target.Loop);
        });
    }

    /// <summary><c>window.postMessage(message, options)</c>.</summary>
    /// <param name="message">The value to clone.</param>
    /// <param name="options">The target origin (default <c>/</c>) and transfer list.</param>
    public virtual partial void PostMessage(object? message, WindowPostMessageOptions? options) =>
        PostMessage(message, options?.TargetOrigin ?? "/", options?.Transfer ?? []);
}
