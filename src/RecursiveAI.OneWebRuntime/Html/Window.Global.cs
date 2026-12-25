using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;
using RecursiveAI.OneWebRuntime.Navigation;
using System;
using RecursiveAI.OneWebRuntime.Host;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using ElementNamespace = RecursiveAI.OneHtml.ElementNamespace;
using MutableNode = RecursiveAI.OneHtml.Mutation.MutableNode;
using NodeKind = RecursiveAI.OneHtml.NodeKind;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The browsing-context members of <c>Window</c> (HTML §7.2, §7.3): a window that is its own <c>window</c>, <c>self</c>, <c>frames</c>, <c>top</c>
/// and <c>parent</c>, because the environment has one top-level browsing context and no child contexts yet, and the timer methods that take
/// a function or a string (§8.6).
/// </summary>
public partial class Window
{
    private string _name = "";
    private string _status = "";
    private object? _opener;
    private bool _openerReplaced;

    internal override DomHost? Context => _scripting?.Dom;

    /// <summary>Implements <c>window</c>: this window (HTML §7.2.2.1; script sees its WindowProxy).</summary>
    public virtual partial Window WindowProxy => this;

    /// <summary>Implements <c>self</c>.</summary>
    public virtual partial Window Self => this;

    /// <summary>Implements <c>frames</c>: this window, the proxy of the browsing context's own window.</summary>
    public virtual partial Window Frames => this;

    /// <summary>Implements <c>top</c>: this window; a top-level browsing context is its own top.</summary>
    public virtual partial Window? Top => Scripting.Navigable is { } n ? (n.IsDetached || Scripting.LeftBehind ? null : n.Top.ActiveWindow) : this;

    /// <summary>Implements <c>parent</c>: this window for a top-level browsing context (§7.3.3).</summary>
    public virtual partial Window? Parent => Scripting.Navigable is { } n ? (n.IsDetached || Scripting.LeftBehind ? null : (n.Parent ?? n).ActiveWindow) : this;

    /// <summary>Implements <c>length</c>: the number of child browsing contexts, always 0 for now.</summary>
    public virtual partial uint Length => (uint)(Scripting.Navigable is { } n && ReferenceEquals(n.ActiveContext, Scripting) ? n.Children.Count : 0);

    /// <summary>Implements <c>frameElement</c>: null for a top-level browsing context.</summary>
    public virtual partial Element? FrameElement =>
        Scripting.Navigable is { Parent: { } parent, IsDetached: false } n && Hosting.OriginAccess.SameOrigin(Scripting, parent.ActiveContext) ? n.ContainerElement : null;

    /// <summary>Implements <c>closed</c>.</summary>
    public virtual partial bool Closed => Context?.Scripting?.Navigable?.IsClosed ?? false;

    /// <summary>Implements <c>document</c>.</summary>
    /// <exception cref="InvalidOperationException">The script environment was made without a document.</exception>
    public virtual partial Document Document => Context?.DocumentObject ?? throw new InvalidOperationException("This window has no document.");

    /// <summary>Implements <c>name</c>: the browsing context name.</summary>
    public virtual partial string Name
    {
        get => Context?.Scripting is { Navigable: { } navigable } scripting ? (scripting.LeftBehind ? scripting.LeftName : navigable.Name) : _name;
        set
        {
            _name = value ?? "";
            if (Context?.Scripting is { LeftBehind: true } left)
            {
                left.LeftName = _name;
            }

            if (Context?.Scripting?.Navigable is { } navigable && ReferenceEquals(navigable.ActiveContext, Context.Scripting))
            {
                navigable.Name = _name;
                navigable.Parent?.FramesChanged();
            }
        }
    }

    /// <summary>Implements <c>status</c>.</summary>
    public virtual partial string Status
    {
        get => _status;
        set => _status = value ?? "";
    }

    /// <summary>
    /// Implements <c>opener</c>: the window or frame that opened this one. Setting null lets go of it for good; another value shadows it.
    /// </summary>
    public virtual partial object? Opener
    {
        get => _openerReplaced ? _opener
            : Context?.Scripting?.Navigable is { IsClosed: false } navigable && ReferenceEquals(navigable.ActiveContext, Context.Scripting)
                ? navigable.Opener?.ActiveWindow
                : null;
        set
        {
            if (value is null && !_openerReplaced)
            {
                Context?.Scripting?.Navigable?.Disown();
                return;
            }

            _openerReplaced = true;
            _opener = value;
        }
    }

    /// <summary>Implements <c>event</c> (the current event, DOM §2.2 legacy): not tracked yet, so undefined as outside a dispatch.</summary>
    public virtual partial Event? Event => null;

    /// <summary>Implements <c>originAgentCluster</c>.</summary>
    public virtual partial bool OriginAgentCluster => false;

    /// <summary>
    /// Implements <c>close()</c>: a window a page opened, or one with a single history entry, closes when the host makes windows
    /// (<see cref="WebHost.Windows"/>); otherwise nothing happens (§7.3.3).
    /// </summary>
    public virtual partial void Close()
    {
        if (Context?.Scripting is { LeftBehind: false, Navigable: { } navigable })
        {
            navigable.CloseFromScript();
        }
    }

    /// <summary>Implements <c>stop()</c>: nothing is loading.</summary>
    public virtual partial void Stop()
    {
        // Loading is not stopped here, except a navigation the page is watching through the navigation API.
        if (Scripting.NavigationApi is { HasOngoing: true } navigation)
        {
            Scripting.Navigable?.CancelNavigation();
            navigation.AbortAll();
        }
    }

    /// <summary>Implements <c>focus()</c>.</summary>
    public virtual partial void Focus()
    {
    }

    /// <summary>Implements <c>blur()</c>.</summary>
    public virtual partial void Blur()
    {
    }

    /// <summary>
    /// Implements <c>open(url, target, features)</c>: the window or frame <c>target</c> names, or a new one the host makes
    /// (<see cref="WebHost.Windows"/>), navigated to <c>url</c>. Null when nothing could be opened, and always with <c>noopener</c> or
    /// <c>noreferrer</c>.
    /// </summary>
    /// <exception cref="DomException"><c>SyntaxError</c> when <paramref name="url"/> is not a URL.</exception>
    public virtual partial Window? Open(string url, string target, string features)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(features);
        // The entry settings object: the script that called, whose base URL the address is relative to.
        ScriptingContext source = ScriptingContext.Current ?? Scripting;
        if (source.Navigable is not { } opener || !ReferenceEquals(opener.ActiveContext, source))
        {
            return null;
        }

        UrlRecord? address = null;
        if (url.Length > 0)
        {
            address = UrlParser.Parse(url, UrlParser.Parse(source.DocumentObject?.BaseUrl ?? source.DocumentUrl.AbsoluteUri, null), source.DocumentObject?.UrlEncoding)
                ?? throw WebErrors.Dom("Failed to execute 'open' on 'Window': Unable to open a window with invalid URL '" + url + "'.", "SyntaxError");
        }

        if (address is { Scheme: "about" } && address.Serialize().StartsWith("about:blank", StringComparison.Ordinal))
        {
            address = null;
        }

        // Asked before a new window consumes it.
        bool activated = source.HasUserActivation;
        WindowFeatures parsed = WindowFeatures.Parse(features);
        Uri? destination = address is null ? null : SessionHistory.AsUri(address);
        Navigable? chosen = opener.ChooseTarget(source, target.Length == 0 ? "_blank" : target, destination, parsed.NoOpener, parsed.NoReferrer, out _, parsed);
        if (chosen is null)
        {
            return null;
        }

        if (destination is not null)
        {
            var request = new NavigationRequest(destination, NavigationKind.Push) { Referrer = parsed.NoReferrer ? null : source.DocumentUrl, Activated = activated };
            if (chosen == opener)
            {
                chosen.Navigate(source, request);
            }
            else
            {
                chosen.NavigateFrom(source, request);
            }
        }

        // Script sees it through its WindowProxy, which gives another origin only what HTML allows.
        return parsed.NoOpener || parsed.NoReferrer ? null : chosen.ActiveWindow;
    }

    /// <summary>Implements <c>alert()</c>.</summary>
    public virtual partial void Alert() => Alert(string.Empty);

    /// <summary>Implements <c>alert(message)</c>: shown by the host's <see cref="Host.WebHost.Dialogs"/>; with none, nothing happens.</summary>
    public virtual partial void Alert(string message) => Scripting.ShowDialog(ScriptDialogKind.Alert, message, string.Empty);

    /// <summary>Implements <c>confirm(message)</c>: the host's answer; false with no handler, as when the user dismisses it.</summary>
    public virtual partial bool Confirm(string message) => Scripting.ShowDialog(ScriptDialogKind.Confirm, message, string.Empty).Accepted;

    /// <summary>Implements <c>prompt(message, default)</c>: the host's answer; null with no handler or when dismissed.</summary>
    public virtual partial string? Prompt(string message, string @default)
    {
        ScriptDialogAnswer answer = Scripting.ShowDialog(ScriptDialogKind.Prompt, message, @default);
        return answer.Accepted ? answer.Text ?? @default : null;
    }

    /// <summary>Implements <c>print()</c>.</summary>
    public virtual partial void Print() => Scripting.Print();

    /// <summary>Implements <c>captureEvents()</c> (obsolete: does nothing).</summary>
    public virtual partial void CaptureEvents()
    {
    }

    /// <summary>Implements <c>releaseEvents()</c> (obsolete: does nothing).</summary>
    public virtual partial void ReleaseEvents()
    {
    }

    /// <summary>
    /// Implements the named property getter (HTML §7.3.3 "named access on the Window object"): the <c>embed</c>, <c>form</c>, <c>img</c> or
    /// <c>object</c> element of that <c>name</c>, or the element with that id; a live <c>HTMLCollection</c> when those are several; else null.
    /// Child windows are properties of the global itself. Several elements that share only an id answer the first.
    /// </summary>
    public virtual partial object this[string name]
    {
        get
        {
            if (Context?.DocumentObject is not { } document || string.IsNullOrEmpty(name))
            {
                return null!;
            }

            // Both lookups are indexed: a script probing for a global that is not there must not walk the document.
            Element? byId = document.GetElementById(name);
            MutableNode? first = null;
            int count = 0;
            foreach (MutableNode node in document.NamedElements.Lookup(name))
            {
                if (NamedOnWindow(node, name))
                {
                    first ??= node;
                    count++;
                }
            }

            if (first is not { } named)
            {
                return byId!;
            }

            Element element = (Element)document.Context!.Wrap(named)!;
            return count == 1 && (byId is null || byId == element)
                ? element
                : LiveHtmlCollection.ForFilter(document, n => NamedOnWindow(n, name) || (n.Kind == NodeKind.Element && n.GetAttribute("id") == name), "id", "name");
        }
    }

    private static bool NamedOnWindow(MutableNode n, string name) =>
        n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html && n.LocalName is "embed" or "form" or "img" or "object" && n.GetAttributeNS(null, "name") == name;

    /// <summary>Implements <c>setTimeout(handler, timeout, ...arguments)</c> (§8.6): a function is called with the arguments, a string is run as a classic script.</summary>
    public virtual partial int SetTimeout(Union<string, Function> handler, int timeout, params IReadOnlyList<object?> arguments) =>
        Scripting.Timers.SetTimeout(TimerCallback(handler, arguments), timeout);

    /// <summary>Implements <c>setInterval(handler, timeout, ...arguments)</c> (§8.6).</summary>
    public virtual partial int SetInterval(Union<string, Function> handler, int timeout, params IReadOnlyList<object?> arguments) =>
        Scripting.Timers.SetInterval(TimerCallback(handler, arguments), timeout);

    private Action TimerCallback(Union<string, Function> handler, IReadOnlyList<object?> arguments)
    {
        if (handler.Is2)
        {
            Function f = handler.As2();
            object?[] saved = [.. arguments];
            return () => f(saved);
        }
        // HTML §8.6 step 7.2: a string handler is compiled and run as a script.
        string text = handler.As1();
        if (!Scripting.AllowsCodeGeneration(text))
        {
            return static () => { };
        }

        return () => Scripting.Realm.Js.Evaluate(text, "timer handler");
    }
}
