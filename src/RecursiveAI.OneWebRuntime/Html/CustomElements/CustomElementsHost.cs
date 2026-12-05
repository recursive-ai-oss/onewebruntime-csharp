using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Mut = RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The custom element machinery of one document (HTML 4.13): the mutable layer's registry wired to the event loop, the document's DOM host
/// and the host seams, plus the script-facing registry object. It is created with the document's DOM behaviour and lives as long as it.
/// </summary>
/// <remarks>
/// <para><b>What it sets on the mutable layer's registry.</b> <c>AutomaticReactionScopes</c> is off: the specification's
/// <c>[CEReactions]</c> bracket is explicit, and <see cref="EnterReactions"/> is the one call the generated bindings (and the C# members
/// whose IDL carries <c>[CEReactions]</c>) make around an operation. The backup element queue is drained by a microtask on the document's
/// microtask queue. "Perform a microtask checkpoint" before a parser-created element's construction runs the queue only while
/// <see cref="ScriptStackIsEmpty"/> says no script is running. Exceptions thrown by constructors and callbacks go to
/// <see cref="ExceptionReporter"/> ("report an exception").</para>
/// <para>Threading: event-loop thread only.</para>
/// </remarks>
internal sealed partial class CustomElementsHost
{
    private readonly Dictionary<string, TaskCompletionSource<Mut.CustomElementDefinition>> _whenDefined = new(StringComparer.Ordinal);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Mut.ElementInternals, ElementInternals> _internals = new();
    private readonly HashSet<ulong> _shadowBeforeConstruction = [];
    private CustomElementRegistry? _registryObject;

    /// <summary>Wires the document's custom element registry.</summary>
    /// <param name="document">The mutable document.</param>
    /// <param name="bridge">The document's DOM behaviour.</param>
    /// <param name="microtasks">The event loop's microtask queue; the backup element queue is processed from it.</param>
    /// <param name="host">The host seams; null uses the defaults (console output is dropped).</param>
    public CustomElementsHost(MutableDocument document, IDomBridge bridge, IMicrotasks microtasks, WebHost? host = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(microtasks);
        Document = document;
        Bridge = bridge;
        Microtasks = microtasks;
        Seams = host ?? new WebHost();
        ExceptionReporter = ReportToConsole;
        Core = document.CustomElements;
        Core.AutomaticReactionScopes = false;
        Core.BackupQueueMicrotaskRequested = () => Microtasks.Enqueue(Core.ProcessBackupElementQueue);
        Core.PerformMicrotaskCheckpoint = () =>
        {
            if (ScriptStackIsEmpty())
            {
                Microtasks.PerformCheckpoint();
            }
        };
        Core.ExceptionReporter = ex => ExceptionReporter(ex);
        Core.Defined = OnDefined;
    }

    /// <summary>The mutable document.</summary>
    public MutableDocument Document { get; }

    /// <summary>The mutable layer's registry: definitions, element states, reactions.</summary>
    public Mut.CustomElementRegistry Core { get; }

    /// <summary>The document's DOM behaviour.</summary>
    public IDomBridge Bridge { get; }

    /// <summary>The event loop's microtask queue.</summary>
    public IMicrotasks Microtasks { get; }

    /// <summary>The host seams.</summary>
    public WebHost Seams { get; }

    /// <summary>Whether no script is running on the event-loop thread; the parser's pre-construction microtask checkpoint runs only then. Default: always true.</summary>
    public Func<bool> ScriptStackIsEmpty { get; set; } = static () => true;

    /// <summary>
    /// "Report an exception": called with every exception a custom element constructor or callback throws. The default writes it to the
    /// host console as an error; the event loop replaces it with the window's <c>error</c> event dispatch.
    /// </summary>
    public Action<Exception> ExceptionReporter { get; set; }

    /// <summary>The script-facing <c>CustomElementRegistry</c> object of the document (<c>window.customElements</c>).</summary>
    public CustomElementRegistry Registry => _registryObject ??= new CustomElementRegistry(this);

    /// <summary>
    /// The <c>[CEReactions]</c> bracket (HTML 4.13.6): pushes an element queue; disposing pops it and runs the reactions queued meanwhile.
    /// Generated bindings call it around every operation whose IDL carries the extended attribute.
    /// </summary>
    public ReactionsScope EnterReactions() => Core.EnterReactionsScope();

    private void ReportToConsole(Exception ex) =>
        Seams.Console.Write(new ConsoleMessage(ConsoleLevel.Error, "Uncaught " + ex.GetType().Name + ": " + ex.Message, [], Stack: ex.StackTrace));

    // ---- whenDefined (HTML 4.13.4) ----

    private void OnDefined(Mut.CustomElementDefinition definition)
    {
        // Define step 21: resolve the promise for this name once the upgrades have been queued.
        if (_whenDefined.Remove(definition.Name, out var source))
        {
            source.TrySetResult(definition);
        }
    }

    /// <summary>
    /// <c>whenDefined(name)</c> as a task of the definition: already complete when the name is defined, faulted with a <c>SyntaxError</c> for
    /// a name that is not a valid custom element name, else completed by the <c>define</c> that defines it.
    /// </summary>
    public Task<Mut.CustomElementDefinition> WhenDefined(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!CustomElementNames.IsValid(name))
        {
            return Task.FromException<Mut.CustomElementDefinition>(
                new RecursiveAI.OneWebRuntime.Dom.DomException("'" + name + "' is not a valid custom element name.", "SyntaxError"));
        }

        if (Core.Get(name) is { } existing)
        {
            return Task.FromResult(existing);
        }

        if (!_whenDefined.TryGetValue(name, out var source))
        {
            source = new TaskCompletionSource<Mut.CustomElementDefinition>(TaskCreationOptions.RunContinuationsAsynchronously);
            _whenDefined[name] = source;
        }

        return source.Task;
    }

    // ---- elements and their objects ----

    /// <summary>The platform object of an element node.</summary>
    public HTMLElement ElementObject(MutableNode node) => Bridge.GetElement(node);

    /// <summary>
    /// The "HTML element constructor" steps (HTML 3.2.8.1) for a script class that extends an HTML interface: finds the definition whose
    /// constructor is <paramref name="newTarget"/>, runs the construction stack rules and returns the element to hand back to the class's
    /// constructor. The generated binding of <c>HTMLElement</c> and of the interfaces that customized built-ins extend calls it from its
    /// constructor, then sets the returned element's wrapper prototype from <c>newTarget.prototype</c> (step 11 and 12 of the
    /// specification), also for an element that is being upgraded.
    /// </summary>
    /// <param name="realm">The realm the constructor runs in; errors are its <c>TypeError</c>s.</param>
    /// <param name="newTarget">The constructor <c>new</c> was applied to, as the definition's <see cref="Mut.CustomElementDefinition.ConstructorIdentity"/>.</param>
    /// <param name="activeFunction">The interface constructor that is running (the binding's own constructor object).</param>
    /// <param name="validLocalNames">The local names the running interface covers (HTML 3.2.8.1 "valid local name"); null for <c>HTMLElement</c>, which covers none.</param>
    public HTMLElement ConstructForScript(WebRealm realm, object newTarget, object activeFunction, IReadOnlyCollection<string>? validLocalNames)
    {
        ArgumentNullException.ThrowIfNull(realm);
        // Steps 1-2: the registry the constructor was defined in; a constructor that isn't one is an illegal call.
        string? name = Core.GetName(newTarget);
        var definition = name is null ? null : Core.Get(name);
        if (definition is null)
        {
            throw realm.Js.NewException("TypeError", "Illegal constructor");
        }

        if (!definition.IsCustomizedBuiltIn)
        {
            // Step 5: new HTMLElement() itself is not a custom element constructor.
            if (ReferenceEquals(newTarget, activeFunction))
            {
                throw realm.Js.NewException("TypeError", "Illegal constructor");
            }
        }
        else if (validLocalNames is null || !Contains(validLocalNames, definition.LocalName))
        {
            // Step 6.1: a customized built-in must extend the interface of the element it customizes.
            throw realm.Js.NewException("TypeError", "Illegal constructor");
        }

        MutableNode node;
        try
        {
            node = Core.ConstructHtmlElement(definition);
        }
        catch (Mut.DomException e) when (e.Kind == Mut.DomExceptionKind.TypeError)
        {
            throw realm.Js.NewException("TypeError", e.Message);
        }

        NoteShadowBeforeConstruction(node);
        return Bridge.GetElement(node);
    }

    private static bool Contains(IReadOnlyCollection<string> names, string name)
    {
        foreach (string n in names)
        {
            if (string.Equals(n, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // ---- ElementInternals ----

    /// <summary><c>attachInternals()</c> (HTML 4.13.7): the object wrapping the mutable layer's internals of <paramref name="element"/>.</summary>
    public ElementInternals AttachInternals(HTMLElement element)
    {
        var node = Bridge.NodeOf(element);
        try
        {
            var inner = Core.AttachInternals(node);
            var made = new ElementInternals(this, inner, element);
            element.FaceInternals = inner;
            _internals.Add(inner, made);
            return made;
        }
        catch (Mut.DomException e)
        {
            throw RecursiveAI.OneWebRuntime.Dom.DomException.Translate(e);
        }
    }

    /// <summary>Records that <paramref name="element"/> already has a shadow root when its constructor starts, so that root is not available to its internals.</summary>
    internal void NoteShadowBeforeConstruction(MutableNode element)
    {
        if (element.IsShadowHost)
        {
            _shadowBeforeConstruction.Add(element.Key);
        }
    }

    /// <summary>Whether <paramref name="element"/>'s shadow root was attached while the element was precustomized or custom (DOM "available to element internals").</summary>
    internal bool ShadowIsAvailableToInternals(MutableNode element) =>
        element.IsShadowHost
        && Core.GetState(element) is CustomElementState.Precustomized or CustomElementState.Custom
        && !_shadowBeforeConstruction.Contains(element.Key);

    /// <summary>Runs <paramref name="action"/> in a reactions scope and translates the mutable layer's DOM exceptions.</summary>
    internal void InReactions(Action action)
    {
        try
        {
            using (EnterReactions())
            {
                action();
            }
        }
        catch (Mut.DomException e)
        {
            throw RecursiveAI.OneWebRuntime.Dom.DomException.Translate(e);
        }
    }
}
