using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Fonts;

/// <summary>
/// The CSS Font Loading side of one document (<c>document.fonts</c>) or worker (<c>self.fonts</c>): the set, the <c>FontFace</c> objects that stand over the page's
/// <c>@font-face</c> rules, the faces script made, and the checkpoint at which <c>ready</c> resolves. Event-loop thread only.
/// </summary>
/// <remarks>
/// <para>The renderer loads page fonts synchronously, on the thread that lays text out (CSS Font Loading 3 allows a user agent to load as
/// it likes, §3.3). A CSS-connected face then goes from <c>unloaded</c> to <c>loaded</c> or <c>error</c> inside one operation, and the set
/// fires <c>loading</c> and then <c>loadingdone</c>/<c>loadingerror</c> back to back. A host that fetches the files itself can report such
/// a face as <c>loading</c> meanwhile; a face made from script data is loading while its loop task runs.</para>
/// <para><c>ready</c> resolves at the end of the first rendering update of a document the host lays out (after layout asked for the faces its
/// text needs), and again after every later load. Without a layout provider it is resolved from the start.</para>
/// </remarks>
internal sealed class FontHost
{
    // One of the two: a worker has no document, so no @font-face rules and no layout.
    private readonly DomHost? _host;
    private readonly Hosting.ScriptingContext? _worker;
    private readonly List<FontFace> _css = [];
    private readonly List<FontFace> _script = [];
    private FontFaceSet? _set;
    private bool _framed;
    private int _loading;
    private IFontLayout? _wired;

    internal FontHost(DomHost host)
    {
        _host = host;
        _framed = host.FramesRendered > 0;
    }

    // A worker has no rendering update to wait for, so `ready` resolves as soon as nothing is loading.
    internal FontHost(Hosting.ScriptingContext worker) => (_worker, _framed) = (worker, true);

    internal DomHost? Host => _host;

    internal IFontLayout? Layout => _host?.Services.Provider as IFontLayout;

    private ICanvasHost? Canvas => _host is not null ? _host.Seams.Canvas : _worker!.Environment.Canvas;

    /// <summary>The fonts of the worker or document whose script is running.</summary>
    internal static FontHost Ambient => Hosting.ScriptingContext.Current?.WorkerGlobal is { } scope
        ? scope.FontHost
        : DomHost.Ambient?.Fonts ?? throw new InvalidOperationException("A FontFace needs a current document or worker.");

    internal void QueueTask(Action task) => (_host is not null ? _host.Loop : _worker!.Loop)?.QueueTask(Hosting.TaskSource.Miscellaneous, task);

    internal Uri BaseUrl => (_host is not null ? _host.DocumentUrl : _worker!.DocumentUrl) ?? new Uri("about:blank");

    internal bool PolicyAllows(Uri url) => (_host is not null ? _host.Scripting?.Csp : _worker!.Csp)?.AllowsUrl(Csp.Destinations.Font, url) != false;

    internal ValueTask<ResourceResponse> FetchAsync(Uri url) => _host is not null
        ? _host.Seams.Resolver.FetchAsync(new ResourceRequest(url, ResourceKind.Font) { InitiatorOrigin = _host.InitiatorOrigin }, default)
        : new Files.BlobUrlResolver(_worker!.Environment.BlobUrls, _worker.Environment.Resolver).FetchAsync(new ResourceRequest(url, ResourceKind.Font) { InitiatorOrigin = _worker.Environment.InitiatorOrigin }, default);

    // True when the font is gone from text: only a worker's can be.
    internal bool RemoveFont(byte[] data)
    {
        if (_worker is null || Canvas is not { } canvas)
        {
            return false;
        }

        canvas.RemoveFont(data);
        return true;
    }

    // Without anything that reads fonts, every file is taken for one.
    internal bool IsUsableFont(byte[] data) => Layout?.IsUsableFont(data) ?? Canvas?.IsUsableFont(data) ?? true;

    // Makes a loaded face available to text: the page's, or in a worker the text of its canvases.
    internal bool AddFont(byte[] data, string family, float? weight, bool? italic) =>
        Layout?.AddScriptFont(data, family, weight, italic) ?? (_worker is not null && Canvas?.AddFont(data, family, weight, italic) == true);

    internal FontFaceSet Set => _set ??= FontFaceSet.Make(this);

    internal IReadOnlyList<FontFace> CssFaces => _css;

    internal List<FontFace> ScriptFaces => _script;

    internal int Loading => _loading;

    // The faces in set order: CSS-connected faces by rule, then the ones script added (CSS Font Loading 3 §3.2).
    internal IEnumerable<FontFace> All()
    {
        Sync();
        // A copy: loading a face, or a listener its events reach, changes the lists while they are walked.
        return [.. _css, .. _script];
    }

    /// <summary>Brings the CSS-connected faces up to date with the page's rules and takes the layout's notes about what loaded.</summary>
    internal void Sync()
    {
        if (Layout is not { } layout)
        {
            return;
        }
        if (!ReferenceEquals(_wired, layout))
        {
            _wired = layout;
        }
        var faces = layout.GetFontFaces();
        var keep = new List<FontFace>(faces.Count);
        var changed = new List<FontFace>();
        int began = 0, ended = 0;
        foreach (PageFontFaceData data in faces)
        {
            FontFace? f = _css.Find(x => x.CssKey == data.Key);
            bool wasLoading = f?.Status == FontFaceLoadStatus.Loading;
            if (f is null)
            {
                f = FontFace.FromPage(this, data);
                if (f.Status is FontFaceLoadStatus.Loaded or FontFaceLoadStatus.Error)
                {
                    changed.Add(f);
                }
            }
            else if (f.ApplyState(data.State))
            {
                changed.Add(f);
            }
            if (wasLoading != (f.Status == FontFaceLoadStatus.Loading))
            {
                _ = wasLoading ? ended++ : began++;
            }
            keep.Add(f);
        }
        ended += _css.Count(f => f.Status == FontFaceLoadStatus.Loading && !keep.Contains(f));
        _css.Clear();
        _css.AddRange(keep);
        while (layout.TryDequeueFontFaceChange(out _))
        {
            // The status changes are read from the faces' states above; the queue only has to be emptied.
        }
        // Counted before any event is fired: a listener may come back here.
        bool starts = began > 0 && _loading == 0;
        _loading += began - ended;
        if (starts && _loading > 0 && _set is { } set)
        {
            set.SetStatusLoading();
            set.FireLoad("loading", []);
        }
        if (changed.Count > 0)
        {
            Fire(changed, announced: ended > 0 || _loading > 0);
        }
        else if (ended > 0 && _loading == 0)
        {
            Set.SetStatusLoaded();
            if (_framed)
            {
                Set.ResolveReady();
            }
        }
    }

    // §3.4: a batch of loads: loading, then loadingdone for the faces that loaded and loadingerror for the ones that failed.
    // Faces that were seen loading have had their "loading" event.
    private void Fire(List<FontFace> faces, bool announced)
    {
        FontFaceSet set = Set;
        if (!announced)
        {
            set.SetStatusLoading();
            set.FireLoad("loading", faces);
        }
        var done = faces.Where(f => f.Status == FontFaceLoadStatus.Loaded).ToList();
        var failed = faces.Where(f => f.Status == FontFaceLoadStatus.Error).ToList();
        FinishLoads(done, failed);
    }

    internal void FinishLoads(List<FontFace> done, List<FontFace> failed)
    {
        FontFaceSet set = Set;
        if (_loading == 0)
        {
            set.SetStatusLoaded();
        }
        if (done.Count > 0)
        {
            set.FireLoad("loadingdone", done);
        }
        if (failed.Count > 0)
        {
            set.FireLoad("loadingerror", failed);
        }
        if (_loading == 0 && _framed)
        {
            set.ResolveReady();
        }
    }

    internal void BeginLoad()
    {
        if (_loading++ == 0 && _set is { } set)
        {
            set.SetStatusLoading();
            set.FireLoad("loading", []);
        }
    }

    internal void EndLoad(FontFace face)
    {
        _loading--;
        if (_script.Contains(face))
        {
            FinishLoads(face.Status == FontFaceLoadStatus.Loaded ? [face] : [], face.Status == FontFaceLoadStatus.Error ? [face] : []);
        }
        else if (_loading == 0)
        {
            Set.SetStatusLoaded();
            if (_framed)
            {
                Set.ResolveReady();
            }
        }
    }

    /// <summary>The last rendering step: layout has asked for the fonts its text needs; note what loaded and settle <c>ready</c>.</summary>
    internal void AfterFrame()
    {
        _framed = true;
        Sync();
        if (_loading == 0 && _set is { } set)
        {
            set.ResolveReady();
        }
    }

    internal void Registered() => Sync();
}

// §2.1 and §3.1 helpers: family lists, descriptor syntax.
internal static class FontSyntax
{
    private static readonly Regex s_unicodeRange = new(@"^\s*(U\+[0-9A-Fa-f?]{1,6}(-[0-9A-Fa-f]{1,6})?\s*)(,\s*U\+[0-9A-Fa-f?]{1,6}(-[0-9A-Fa-f]{1,6})?\s*)*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex s_size = new(@"^(\d+(\.\d+)?|\.\d+)(px|pt|em|rem|ex|ch|vw|vh|vmin|vmax|cm|mm|in|pc|%|q)?(/\S+)?$|^(xx-small|x-small|small|medium|large|x-large|xx-large|xxx-large|smaller|larger)(/\S+)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    /// <summary>The families of a CSS <c>font</c> shorthand value (§3.? "parse a font shorthand"): the list after the size. Null when it does not parse.</summary>
    internal static List<string>? Families(string font)
    {
        if (font.Length > 4096)
        {
            return null;
        }
        // Tokens split at white space outside quotes; the family list starts after the first size token.
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        char quote = '\0';
        foreach (char c in font)
        {
            if (quote != '\0')
            {
                current.Append(c);
                if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                current.Append(c);
            }
            else if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }
        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }
        // CSS-wide keywords are not allowed in a font shorthand here (CSS Font Loading 3 §3.? "parse a font shorthand": the value must not be one).
        if (tokens.Exists(t => t.ToLowerInvariant() is "initial" or "inherit" or "unset" or "revert" or "revert-layer"))
        {
            return null;
        }
        int size = tokens.FindIndex(t => s_size.IsMatch(t));
        if (size < 0 || size == tokens.Count - 1)
        {
            return null;
        }
        var families = new List<string>();
        foreach (string part in string.Join(" ", tokens.Skip(size + 1)).Split(','))
        {
            string name = part.Trim();
            if (name.Length >= 2 && name[0] is '"' or '\'' && name[^1] == name[0])
            {
                name = name[1..^1];
            }
            if (name.Length == 0)
            {
                return null;
            }
            families.Add(name);
        }
        return families;
    }

    internal static bool ValidWeight(string v) =>
        v is "normal" or "bold" or "auto" || v.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d is >= 1 and <= 1000);

    internal static bool ValidStyle(string v)
    {
        string[] p = v.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return p.Length > 0 && (p[0] is "normal" or "italic" or "auto" || p[0] == "oblique");
    }

    internal static bool ValidStretch(string v) =>
        v is "normal" or "auto" or "ultra-condensed" or "extra-condensed" or "condensed" or "semi-condensed" or "semi-expanded" or "expanded" or "extra-expanded" or "ultra-expanded"
        || v.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(p => p.EndsWith('%') && double.TryParse(p.AsSpan(0, p.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out _));

    internal static bool ValidDisplay(string v) => v is "auto" or "block" or "swap" or "fallback" or "optional";

    internal static bool ValidUnicodeRange(string v) => s_unicodeRange.IsMatch(v);

    /// <summary>The first <c>url()</c> or <c>local()</c> source of a <c>src</c> list: (isUrl, value); null when none parses.</summary>
    internal static List<(bool IsUrl, string Value)>? Sources(string src)
    {
        var list = new List<(bool, string)>();
        foreach (Match m in Regex.Matches(src, @"(url|local)\(\s*(?:""([^""]*)""|'([^']*)'|([^)""'\s]*))\s*\)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))
        {
            string value = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value;
            list.Add((m.Groups[1].Value.Equals("url", StringComparison.OrdinalIgnoreCase), value));
        }
        return list.Count == 0 ? null : list;
    }

    internal static float? WeightOf(string v) =>
        v == "bold" ? 700f : v == "normal" ? 400f : float.TryParse(v.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : null;

    internal static bool? ItalicOf(string v) => v.StartsWith("italic", StringComparison.Ordinal) || v.StartsWith("oblique", StringComparison.Ordinal) ? true : v == "normal" ? false : null;
}

/// <summary><c>FontFace</c> (CSS Font Loading 3 §2): one face, from an <c>@font-face</c> rule of the page or made by script from a URL or font data.</summary>
public partial class FontFace
{
    private FontHost? _fonts;
    private string _family = string.Empty, _style = "normal", _weight = "normal", _width = "normal", _unicodeRange = "U+0-10FFFF";
    private string _variant = "normal", _feature = "normal", _variation = "normal", _display = "auto";
    private string _ascent = "normal", _descent = "normal", _lineGap = "normal", _sizeAdjust = "100%";
    private FontFaceLoadStatus _status = FontFaceLoadStatus.Unloaded;
    private TaskCompletionSource<FontFace> _loaded = new();
    private byte[]? _data;
    private List<(bool IsUrl, string Value)>? _sources;
    private bool _registered;

    /// <summary>The identity of the page rule this face stands for; null for a face script made.</summary>
    internal string? CssKey { get; private set; }

    internal FontHost? FontsHost => _fonts;

    internal static FontFace FromPage(FontHost fonts, PageFontFaceData data)
    {
        var f = new FontFace
        {
            _fonts = fonts,
            CssKey = data.Key,
            _family = data.Family,
            _style = data.Style,
            _weight = data.Weight,
            _width = data.Stretch,
            _unicodeRange = data.UnicodeRange,
            _display = data.Display,
        };
        if (data.Overrides is { } o)
        {
            (f._ascent, f._descent, f._lineGap, f._feature, f._variation) = (o.AscentOverride, o.DescentOverride, o.LineGapOverride, o.FeatureSettings, o.VariationSettings);
        }
        f.ApplyState(data.State);
        return f;
    }

    // The renderer's load state for a CSS-connected face; true when the status changed to loaded or error (the caller fires the set's events).
    internal bool ApplyState(FontLoadState state)
    {
        FontFaceLoadStatus now = state switch
        {
            FontLoadState.Loaded => FontFaceLoadStatus.Loaded,
            FontLoadState.Error => FontFaceLoadStatus.Error,
            FontLoadState.Loading => FontFaceLoadStatus.Loading,
            _ => FontFaceLoadStatus.Unloaded,
        };
        // A face that was asked for stays so: the renderer forgets when it is given the page's rules anew.
        if (now == _status || now == FontFaceLoadStatus.Unloaded)
        {
            return false;
        }
        _status = now;
        if (now == FontFaceLoadStatus.Loaded)
        {
            _loaded.TrySetResult(this);
        }
        else if (now == FontFaceLoadStatus.Error)
        {
            Fail("A network error occurred while loading the font.", "NetworkError");
        }
        return now is FontFaceLoadStatus.Loaded or FontFaceLoadStatus.Error;
    }

    private void Fail(string message, string name)
    {
        if (_loaded.TrySetException(new DomException(message, name)))
        {
            _ = _loaded.Task.Exception;
        }
    }

    // §2.2 "FontFace(family, source, descriptors)": data starts loading at once; a URL source waits for load().
    private partial void Construct(string family, object source, FontFaceDescriptors? descriptors)
    {
        ArgumentNullException.ThrowIfNull(family);
        _fonts = FontHost.Ambient;
        _family = family;
        FontFaceDescriptors d = descriptors ?? new FontFaceDescriptors();
        if (!(FontSyntax.ValidStyle(d.Style) && FontSyntax.ValidWeight(d.Weight) && FontSyntax.ValidStretch(d.Width ?? d.Stretch) && FontSyntax.ValidUnicodeRange(d.UnicodeRange) && FontSyntax.ValidDisplay(d.Display)))
        {
            _status = FontFaceLoadStatus.Error;
            Fail("A font face descriptor is not valid.", "SyntaxError");
            return;
        }
        (_style, _weight, _width, _unicodeRange, _display) = (d.Style, d.Weight, d.Width ?? d.Stretch, d.UnicodeRange, d.Display);
        (_feature, _variation, _ascent, _descent, _lineGap) = (d.FeatureSettings, d.VariationSettings, d.AscentOverride, d.DescentOverride, d.LineGapOverride);
        switch (source)
        {
            case string src:
                _sources = FontSyntax.Sources(src);
                if (_sources is null)
                {
                    _status = FontFaceLoadStatus.Error;
                    Fail("The font source is not valid.", "SyntaxError");
                }
                break;
            default:
                byte[]? bytes = ReadBytes(source);
                if (bytes is null)
                {
                    throw WebErrors.TypeError("The source of a FontFace must be a string or font data.");
                }
                _data = bytes;
                _status = FontFaceLoadStatus.Loading;
                // Loading from data finishes in a task of its own, not in the constructor (§2.2 step 4.?: "in parallel").
                _fonts.QueueTask(FinishFromData);
                break;
        }
    }

    private static byte[]? ReadBytes(object source)
    {
        switch (source)
        {
            // What the script bindings make of an ArrayBuffer or a view.
            case Streams.ByteView view:
                return view.Buffer.AsSpan(view.ByteOffset, view.ByteLength).ToArray();
            case byte[] b:
                return b.ToArray();
            case Memory<byte> m:
                return m.ToArray();
            case ReadOnlyMemory<byte> r:
                return r.ToArray();
            case RecursiveAI.OneEcma.JsValue v when (DomHost.Ambient?.ScriptRealm ?? Hosting.ScriptingContext.Current?.Realm) is { } realm:
                return Bindings.Buffers.ToBytes(new Bindings.Arg(realm, "FontFace constructor", "FontFace(string family, object source, FontFaceDescriptors? descriptors)", "source"), v).ToArray();
            default:
                return null;
        }
    }

    private void FinishFromData()
    {
        if (_data is { } data && _status == FontFaceLoadStatus.Loading)
        {
            // §2.3: data that is not a font is a SyntaxError; a font that could not be fetched is a NetworkError.
            Complete(_fonts!.IsUsableFont(data), "SyntaxError");
        }
    }

    private void Complete(bool ok, string error = "NetworkError")
    {
        _status = ok ? FontFaceLoadStatus.Loaded : FontFaceLoadStatus.Error;
        if (ok)
        {
            _loaded.TrySetResult(this);
        }
        else
        {
            Fail("The font data could not be decoded.", error);
        }
        if (ok)
        {
            RegisterWithPage();
        }
        if (_fonts!.ScriptFaces.Contains(this))
        {
            _fonts.EndLoad(this);
        }
    }

    // A script face that is in the set and loaded is available to text under its family.
    internal void RegisterWithPage()
    {
        if (_registered || _data is null || _fonts is not { } fonts || !fonts.ScriptFaces.Contains(this))
        {
            return;
        }
        _registered = fonts.AddFont(_data, _family, FontSyntax.WeightOf(_weight), FontSyntax.ItalicOf(_style));
    }

    // Takes a face script removed from a worker's set out of its canvas text. A document's renderer cannot unregister a font.
    internal void Unregister()
    {
        if (_registered && _fonts is { } fonts && fonts.RemoveFont(_data!))
        {
            _registered = false;
        }
    }

    private void CheckWritable()
    {
        if (CssKey is not null)
        {
            throw new DomException("A face made by an @font-face rule cannot be changed.", "NoModificationAllowedError");
        }
    }

    private string Set(string value, Func<string, bool> valid)
    {
        CheckWritable();
        ArgumentNullException.ThrowIfNull(value);
        return valid(value) ? value : throw new DomException("'" + value + "' is not a valid value for this font descriptor.", "SyntaxError");
    }

    /// <summary>Implements <c>family</c>.</summary>
    public virtual partial string Family
    {
        get => _family;
        set
        {
            CheckWritable();
            ArgumentNullException.ThrowIfNull(value);
            _family = value;
        }
    }

    /// <summary>Implements <c>style</c>: the <c>font-style</c> descriptor. A face from a page rule is read-only (<c>NoModificationAllowedError</c>); an invalid value is a <c>SyntaxError</c>.</summary>
    public virtual partial string Style
    {
        get => _style;
        set => _style = Set(value, FontSyntax.ValidStyle);
    }

    /// <summary>Implements <c>weight</c>: the <c>font-weight</c> descriptor.</summary>
    public virtual partial string Weight
    {
        get => _weight;
        set => _weight = Set(value, FontSyntax.ValidWeight);
    }

    /// <summary>Implements <c>width</c>: the <c>font-stretch</c> descriptor.</summary>
    public virtual partial string Width
    {
        get => _width;
        set => _width = Set(value, FontSyntax.ValidStretch);
    }

    /// <summary>Implements <c>stretch</c>, the alias of <see cref="Width"/> that sets the same descriptor.</summary>
    public virtual partial string Stretch
    {
        get => Width;
        set => Width = value;
    }

    /// <summary>Implements <c>unicodeRange</c>.</summary>
    public virtual partial string UnicodeRange
    {
        get => _unicodeRange;
        set => _unicodeRange = Set(value, FontSyntax.ValidUnicodeRange);
    }

    /// <summary>Implements <c>variant</c> (stored as given; the renderer does not apply it to script faces).</summary>
    public virtual partial string Variant
    {
        get => _variant;
        set => _variant = Set(value, static _ => true);
    }

    /// <summary>Implements <c>featureSettings</c> (stored as given).</summary>
    public virtual partial string FeatureSettings
    {
        get => _feature;
        set => _feature = Set(value, static _ => true);
    }

    /// <summary>Implements <c>variationSettings</c> (stored as given).</summary>
    public virtual partial string VariationSettings
    {
        get => _variation;
        set => _variation = Set(value, static _ => true);
    }

    /// <summary>Implements <c>display</c>.</summary>
    public virtual partial string Display
    {
        get => _display;
        set => _display = Set(value, FontSyntax.ValidDisplay);
    }

    /// <summary>Implements <c>ascentOverride</c> (stored as given).</summary>
    public virtual partial string AscentOverride
    {
        get => _ascent;
        set => _ascent = Set(value, static _ => true);
    }

    /// <summary>Implements <c>descentOverride</c> (stored as given).</summary>
    public virtual partial string DescentOverride
    {
        get => _descent;
        set => _descent = Set(value, static _ => true);
    }

    /// <summary>Implements <c>lineGapOverride</c> (stored as given).</summary>
    public virtual partial string LineGapOverride
    {
        get => _lineGap;
        set => _lineGap = Set(value, static _ => true);
    }

    /// <summary>Implements <c>sizeAdjust</c> (stored as given).</summary>
    public virtual partial string SizeAdjust
    {
        get => _sizeAdjust;
        set => _sizeAdjust = Set(value, static _ => true);
    }

    /// <summary>Implements <c>status</c> (§2.7): <c>unloaded</c>, <c>loading</c>, <c>loaded</c> or <c>error</c>.</summary>
    public virtual partial FontFaceLoadStatus Status => _status;

    /// <summary>Implements <c>loaded</c>: completes when the face has loaded, faults with a <c>DOMException</c> (<c>NetworkError</c> or <c>SyntaxError</c>) when it fails.</summary>
    public virtual partial Task<FontFace> Loaded => _loaded.Task;

    /// <summary>
    /// Implements <c>load()</c> (§2.4): loads the face now. A face from a page rule loads through the renderer; a URL source goes through the
    /// host's resolver (at most 32 MiB); a face from data is already loading.
    /// </summary>
    public virtual partial Task<FontFace> Load()
    {
        if (_status != FontFaceLoadStatus.Unloaded)
        {
            return _loaded.Task;
        }
        FontHost fonts = _fonts ?? throw new InvalidOperationException("The face belongs to no document.");
        if (CssKey is not null)
        {
            fonts.Layout?.LoadFontFaces(_family, string.Empty);
            fonts.Sync();
            return _loaded.Task;
        }
        _status = FontFaceLoadStatus.Loading;
        if (fonts.ScriptFaces.Contains(this))
        {
            fonts.BeginLoad();
        }
        _ = LoadFromUrlAsync(fonts);
        return _loaded.Task;
    }

    private async Task LoadFromUrlAsync(FontHost fonts)
    {
        byte[]? bytes = null;
        try
        {
            foreach (var (isUrl, value) in _sources ?? [])
            {
                if (!isUrl)
                {
                    continue;
                }
                var url = new Uri(fonts.BaseUrl, value);
                // Neither a data: nor a blob: URL reaches the resolver that holds other loads to the policy.
                if (url.Scheme is "data" or "blob" && !fonts.PolicyAllows(url))
                {
                    continue;
                }

                if (url.Scheme == "data")
                {
                    bytes = Fetch.DataUrl.Read(url);
                    if (bytes is not null && fonts.IsUsableFont(bytes))
                    {
                        break;
                    }
                    bytes = null;
                    continue;
                }
                using ResourceResponse response = await fonts.FetchAsync(url);
                if (response.Status is < 200 or >= 300)
                {
                    continue;
                }
                using var ms = new MemoryStream();
                var buffer = new byte[16384];
                int read;
                while ((read = await response.Body.ReadAsync(buffer)) > 0)
                {
                    ms.Write(buffer, 0, read);
                    if (ms.Length > (32 << 20))
                    {
                        throw new InvalidDataException("The font is larger than 32 MiB.");
                    }
                }
                bytes = ms.ToArray();
                if (fonts.IsUsableFont(bytes))
                {
                    break;
                }
                bytes = null;
            }
        }
        catch (Exception e) when (e is ResourceResolverException or InvalidDataException or UriFormatException or IOException)
        {
            bytes = null;
        }
        _data = bytes;
        Complete(bytes is not null);
    }
}
