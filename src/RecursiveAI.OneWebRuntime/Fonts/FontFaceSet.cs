using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Fonts;

/// <summary>
/// <c>FontFaceSet</c> (CSS Font Loading 3 §3), <c>document.fonts</c>: the faces of the page's <c>@font-face</c> rules and the ones script added,
/// with <c>load()</c>, <c>check()</c>, <c>ready</c> and the <c>loading</c>, <c>loadingdone</c> and <c>loadingerror</c> events. See
/// <see cref="FontHost"/> for how the renderer's synchronous loads map onto the specification's states.
/// </summary>
public partial class FontFaceSet
{
    private FontHost? _fonts;
    private FontFaceSetLoadStatus _status = FontFaceSetLoadStatus.Loaded;
    private TaskCompletionSource<FontFaceSet> _ready = new();

    internal static FontFaceSet Make(FontHost fonts)
    {
        var set = new FontFaceSet { _fonts = fonts };
        if (fonts.Layout is null || fonts.Host!.FramesRendered > 0)
        {
            // A document nobody lays out has no text waiting for fonts; one that has rendered already has had its text laid out.
            set._ready.SetResult(set);
        }
        return set;
    }

    internal override DomHost? Context => _fonts?.Host;

    internal void SetStatusLoading()
    {
        _status = FontFaceSetLoadStatus.Loading;
        if (_ready.Task.IsCompleted)
        {
            _ready = new TaskCompletionSource<FontFaceSet>();
        }
    }

    internal void SetStatusLoaded() => _status = FontFaceSetLoadStatus.Loaded;

    internal void ResolveReady() => _ready.TrySetResult(this);

    internal void FireLoad(string type, IReadOnlyList<FontFace> faces) =>
        DispatchEvent(new FontFaceSetLoadEvent(type, new FontFaceSetLoadEventInit { Fontfaces = faces }));

    /// <summary>Implements <c>ready</c> (§3.6): completes when no face is loading and the first rendering update has laid text out; a new promise follows each later batch of loads.</summary>
    public virtual partial Task<FontFaceSet> Ready
    {
        get
        {
            _fonts?.Sync();
            return _ready.Task;
        }
    }

    /// <summary>Implements <c>status</c>: <c>loading</c> while a face loads, otherwise <c>loaded</c>.</summary>
    public virtual partial FontFaceSetLoadStatus Status
    {
        get
        {
            _fonts?.Sync();
            return _status;
        }
    }

    /// <summary>Implements <c>add()</c> (§3.2): adds a face made by script. A face that has loaded becomes available to text under its family; one still loading holds the set in <c>loading</c> until it settles.</summary>
    /// <exception cref="DomException"><c>InvalidModificationError</c> for a face that is in the set through a page rule.</exception>
    public virtual partial FontFaceSet Add(FontFace font)
    {
        ArgumentNullException.ThrowIfNull(font);
        FontHost fonts = _fonts!;
        if (font.CssKey is not null || fonts.ScriptFaces.Contains(font))
        {
            return this;
        }
        fonts.ScriptFaces.Add(font);
        if (font.Status == FontFaceLoadStatus.Loading)
        {
            fonts.BeginLoad();
        }
        else if (font.Status == FontFaceLoadStatus.Loaded)
        {
            font.RegisterWithPage();
        }
        return this;
    }

    /// <summary>Implements <c>delete()</c>: removes a face script added; false for any other. In a worker, text drawn afterwards no longer uses it. A document's renderer cannot unregister a font yet, so its text keeps it.</summary>
    public virtual partial bool Delete(FontFace font)
    {
        ArgumentNullException.ThrowIfNull(font);
        FontHost fonts = _fonts!;
        if (!fonts.ScriptFaces.Remove(font))
        {
            return false;
        }
        if (font.Status == FontFaceLoadStatus.Loading)
        {
            fonts.EndLoad(font);
        }
        font.Unregister();
        return true;
    }

    /// <summary>Implements <c>clear()</c>: removes every face script added.</summary>
    public virtual partial void Clear()
    {
        foreach (FontFace f in _fonts!.ScriptFaces.ToArray())
        {
            Delete(f);
        }
    }

    /// <summary>Implements <c>size</c>: the number of faces, page rules first.</summary>
    public virtual partial uint Size => (uint)_fonts!.All().Count();

    /// <summary>Implements <c>has()</c>.</summary>
    public virtual partial bool Has(FontFace value) => _fonts!.All().Contains(value);

    /// <summary>The faces: those of the page's <c>@font-face</c> rules in rule order, then the ones script added in the order it added them.</summary>
    public virtual partial IEnumerable<FontFace> Values() => _fonts!.All();

    /// <summary>
    /// Implements <c>load()</c> (§3.4): loads the faces of the families in <paramref name="font"/> that cover a character of <paramref name="text"/>
    /// and completes with them; faults with <c>NetworkError</c> when one fails.
    /// </summary>
    /// <exception cref="DomException"><c>SyntaxError</c> when <paramref name="font"/> is not a CSS font shorthand with a family list (a faulted task from script).</exception>
    public virtual partial async Task<IReadOnlyList<FontFace>> Load(string font, string text)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(text);
        List<string> families = FontSyntax.Families(font) ?? throw new DomException("'" + font + "' is not a valid font shorthand.", "SyntaxError");
        FontHost fonts = _fonts!;
        var matched = new List<FontFace>();
        var loads = new List<Task<FontFace>>();
        foreach (string family in families)
        {
            fonts.Layout?.LoadFontFaces(family, text);
            fonts.Sync();
            foreach (FontFace f in fonts.All().Where(f => string.Equals(f.Family, family, StringComparison.OrdinalIgnoreCase)))
            {
                // A rule's face the renderer passed over is not one this font and text need, and it would never settle.
                if (f.CssKey is not null && f.Status == FontFaceLoadStatus.Unloaded)
                {
                    continue;
                }

                matched.Add(f);
                loads.Add(f.Load());
            }
        }
        await Task.WhenAll(loads).ConfigureAwait(true);
        return matched;
    }

    /// <summary>
    /// Implements <c>check()</c> (§3.5): true when none of the faces the font needs for <paramref name="text"/> is still to load; a family
    /// with no face counts as loaded. Loads nothing.
    /// </summary>
    /// <exception cref="DomException"><c>SyntaxError</c> for an invalid shorthand; <c>NetworkError</c> when a matching face failed to load.</exception>
    public virtual partial bool Check(string font, string text)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(text);
        List<string> families = FontSyntax.Families(font) ?? throw new DomException("'" + font + "' is not a valid font shorthand.", "SyntaxError");
        FontHost fonts = _fonts!;
        bool loaded = true;
        foreach (string family in families)
        {
            foreach (FontFace f in fonts.All().Where(f => string.Equals(f.Family, family, StringComparison.OrdinalIgnoreCase)))
            {
                if (f.Status == FontFaceLoadStatus.Error)
                {
                    throw new DomException("The font face '" + family + "' failed to load.", "NetworkError");
                }
                loaded &= f.Status == FontFaceLoadStatus.Loaded || (f.Status != FontFaceLoadStatus.Loading && f.CssKey is not null && (fonts.Layout?.CheckFontFaces(family, text) ?? true));
            }
        }
        return loaded;
    }
}

/// <summary><c>FontFaceSetLoadEvent</c> (CSS Font Loading 3 §3.7): <c>loading</c>, <c>loadingdone</c> and <c>loadingerror</c>, with the faces they concern.</summary>
public partial class FontFaceSetLoadEvent
{
    private IReadOnlyList<FontFace> _fontfaces = [];

    private partial void Construct(string type, FontFaceSetLoadEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _fontfaces = eventInitDict?.Fontfaces ?? [];
    }

    /// <summary>Implements <c>fontfaces</c>.</summary>
    public virtual partial IReadOnlyList<FontFace> Fontfaces => _fontfaces;
}
