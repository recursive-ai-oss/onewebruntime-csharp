using System;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using Mut = RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Implements the <c>CustomElementRegistry</c> interface (HTML 4.13.4) over the mutable layer's registry.</summary>
public partial class CustomElementRegistry
{
    internal override Html.CustomElementsHost? ReactionHost => _host;

    // The script environment of the document this is the global registry of; null for a scoped registry.
    internal Hosting.ScriptingContext? GlobalOf => _host is { } host && !Core.IsScoped && host.Bridge is Dom.DomHost dom ? dom.Scripting : null;

    private CustomElementsHost? _host;
    private Mut.CustomElementRegistry? _core;

    internal CustomElementRegistry(CustomElementsHost host, Mut.CustomElementRegistry core)
        : this(default(InheritanceToken))
    {
        _host = host;
        _core = core;
    }

    /// <summary>
    /// The behaviour of the <c>CustomElementRegistry()</c> constructor (HTML §4.13.4): a scoped registry that belongs to the current document. It
    /// takes autonomous definitions only, and applies to the shadow roots and elements it is given (<c>attachShadow</c>, <c>createElement</c>
    /// and <c>importNode</c> options, <see cref="Initialize(Node)"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">No document is active on this thread, or the document has no event loop.</exception>
    private partial void Construct()
    {
        var host = (DomHost.ForConstructor().CustomElements
            ?? throw new InvalidOperationException("The document has no event loop, so it cannot make a custom element registry."));
        _host = host;
        _core = host.CreateScopedCore();
        host.Adopt(_core, this);
    }

    private CustomElementsHost Host =>
        _host ?? throw new InvalidOperationException("This registry has no document.");

    /// <summary>The mutable layer's registry this object stands for.</summary>
    internal Mut.CustomElementRegistry Core => _core ?? Host.Core;

    /// <summary>
    /// Implements <c>define</c> for a constructor that is a C# delegate: the delegate must construct the class (<c>() =&gt; new MyElement()</c>)
    /// and return it. Prefer <see cref="Define{T}(string, Func{T}, CustomElementOptions?)"/>, which also takes the class's declarations; this form
    /// declares no observed attributes and no form association. The checks and their exceptions are those of the specification: an invalid
    /// name is a <c>SyntaxError</c>; a name, class or constructor already defined is a <c>NotSupportedError</c>.
    /// </summary>
    /// <exception cref="System.InvalidOperationException">A <c>define</c> check failed.</exception>
    protected virtual partial void DefineCore(string name, CustomElementConstructor constructor, ElementDefinitionOptions? options)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(constructor);
        if (constructor.Target is IScriptCallable script)
        {
            // A script class: the definition reads the class's own properties (HTML 4.13.4 define, steps 14 to 19).
            Host.DefineFromScript(Core, script.Realm, name, JsValue.FromObject(script.ScriptObject), options?.Extends);
            return;
        }

        Register(new ClrDefinition(Host, name, constructor, () => constructor(), new CustomElementOptions { Extends = options?.Extends }));
    }

    /// <summary>
    /// Defines the C# class <typeparamref name="T"/> as the custom element <paramref name="name"/>: elements with that tag name (or, for a
    /// customized built-in, <c>is</c> value) are created as <typeparamref name="T"/> objects from markup, <c>createElement</c>, <c>innerHTML</c>
    /// and upgrades, and existing ones in the document are upgraded. Same checks and exceptions as <c>define</c>.
    /// </summary>
    /// <typeparam name="T">The class. Derive from <see cref="CustomElement"/>, or implement <see cref="ICustomElement"/> on a class of the
    /// built-in element being customized, to receive lifecycle callbacks. Each class can be defined once.</typeparam>
    /// <param name="name">The tag name (the <c>is</c> value for a customized built-in).</param>
    /// <param name="create">Calls the class's constructor, <c>static () =&gt; new MyElement()</c>. The registry calls it while it makes the
    /// element, so the constructor runs with the object already bound to that element. A delegate rather than a <c>new()</c> constraint keeps
    /// the call free of reflection and lets constructor exceptions arrive unwrapped.</param>
    /// <param name="options">What the class declares; null declares nothing.</param>
    /// <exception cref="System.InvalidOperationException">A <c>define</c> check failed (the DOM exception, with its name, as <c>DOMException</c>).</exception>
    /// <remarks>
    /// Existing elements are upgraded only when no object stands for them yet. An element whose object already exists as a plain
    /// <see cref="HTMLElement"/> (for instance one returned by a query before the class was defined) cannot change class: its upgrade
    /// fails and is reported. Define classes before code looks the elements up.
    /// </remarks>
    public void Define<T>(string name, Func<T> create, CustomElementOptions? options = null)
        where T : HTMLElement
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(create);
        Register(new ClrDefinition(Host, name, typeof(T), () => create(), options ?? new CustomElementOptions()));
    }

    private void Register(Mut.CustomElementDefinition definition)
    {
        Host.NoteDefinition(definition);
        Host.InReactions(() => Core.Define(definition));
    }

    /// <summary>Implements <c>get</c>: the constructor delegate of the definition for <paramref name="name"/>, or null. Calling it creates a new element (a new object of the class).</summary>
    public virtual partial CustomElementConstructor? Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Core.Get(name) is IConstructible c ? c.Constructor : null;
    }

    /// <summary>Implements <c>getName</c>: the name a constructor delegate returned by <see cref="Get"/> is defined under, or null.</summary>
    public virtual partial string? GetName(CustomElementConstructor constructor)
    {
        ArgumentNullException.ThrowIfNull(constructor);
        foreach (var definition in Core.Definitions)
        {
            if (definition is IConstructible c && (c.Constructor == constructor || Equals(definition.ConstructorIdentity, constructor) || (constructor.Target is IScriptCallable s && Equals(definition.ConstructorIdentity, s.ScriptObject))))
            {
                return definition.Name;
            }
        }

        return null;
    }

    /// <summary>
    /// Implements <c>whenDefined</c>: completes with the constructor once <paramref name="name"/> is defined (at once when it already is); faults
    /// with a <c>SyntaxError</c> for a name that is not a valid custom element name.
    /// </summary>
    public virtual partial Task<CustomElementConstructor> WhenDefined(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        // HTML 4.13.4 whenDefined: a name that is not valid, or is defined already, gets a promise settled at once, new each call; a name still
        // to be defined gets the one promise of the promise map, settled by the define that defines it.
        if (!CustomElementNames.IsValid(name))
        {
            var failed = new TaskCompletionSource<CustomElementConstructor>(ImmediatePromiseState.Instance);
            failed.SetException(new Dom.DomException("'" + name + "' is not a valid custom element name.", "SyntaxError"));
            return failed.Task;
        }
        if (Core.Get(name) is IConstructible defined)
        {
            var done = new TaskCompletionSource<CustomElementConstructor>(ImmediatePromiseState.Instance);
            done.SetResult(defined.Constructor);
            return done.Task;
        }
        if (_whenDefined.TryGetValue(name, out var pending))
        {
            return pending;
        }
        var source = new TaskCompletionSource<CustomElementConstructor>(ImmediatePromiseState.Instance);
        _whenDefined[name] = source.Task;
        _ = Host.WhenDefined(Core, name).ContinueWith(
            definition =>
            {
                _whenDefined.Remove(name);
                source.SetResult(((IConstructible)definition.Result).Constructor);
            },
            System.Threading.CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return source.Task;
    }

    private readonly System.Collections.Generic.Dictionary<string, Task<CustomElementConstructor>> _whenDefined = new(StringComparer.Ordinal);

    /// <summary>Implements <c>upgrade</c>: upgrades every element of the shadow-including inclusive subtree of <paramref name="root"/> that has a definition.</summary>
    protected virtual partial void UpgradeCore(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        Host.InReactions(() => Core.Upgrade(Host.Bridge.NodeOf(root)));
    }

    /// <summary>
    /// Implements <c>initialize(root)</c> (HTML §4.13.4): gives this registry to <paramref name="root"/> and to the descendants that have none, then
    /// upgrades the elements that now have it.
    /// </summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> for a global registry given a document or template content, or a node of another document.</exception>
    protected virtual partial void InitializeCore(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        Host.InReactions(() => Core.Initialize(Host.Bridge.NodeOf(root)));
    }
}

/// <summary>A definition that can hand out its constructor as a <see cref="CustomElementConstructor"/>.</summary>
internal interface IConstructible
{
    /// <summary>The constructor; calling it makes a new element.</summary>
    CustomElementConstructor Constructor { get; }
}
