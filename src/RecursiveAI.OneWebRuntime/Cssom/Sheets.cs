using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using RecursiveAI.OneHtml.Css;
using OneHtmlMediaQueryList = RecursiveAI.OneHtml.Css.MediaQueryList;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using NodeKind = RecursiveAI.OneHtml.NodeKind;

using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Cssom;

public partial class MediaList
{
    private List<string> _queries = [];
    private Action? _changed;

    internal MediaList(string text, Action? changed)
        : this()
    {
        _queries = Split(text);
        _changed = changed;
    }

    /// <summary>The normal form of a media query list text (comma separated, invalid queries as <c>not all</c>).</summary>
    /// <param name="text">A media query list.</param>
    internal static string Normalize(string text) => string.Join(", ", Split(text));

    private static List<string> Split(string text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        OneHtmlMediaQueryList list = OneHtmlMediaQueryList.Parse(text);
        foreach (MediaQuery q in list.Queries)
        {
            result.Add(q.IsValid ? q.Text : "not all");
        }

        return result;
    }

    /// <summary>Implements <c>mediaText</c> (CSSOM §6.3): the serialized list; the setter parses a new one.</summary>
    public virtual partial string MediaText
    {
        get => string.Join(", ", _queries);
        set
        {
            _queries = Split(value ?? string.Empty);
            _changed?.Invoke();
        }
    }

    /// <summary>Implements <c>length</c>.</summary>
    public virtual partial uint Length => (uint)_queries.Count;

    /// <summary>Implements <c>item</c>: the medium at <paramref name="index"/>, or null.</summary>
    /// <param name="index">Zero-based index.</param>
    public virtual partial string? Item(uint index) => index < _queries.Count ? _queries[(int)index] : null;

    /// <summary>Implements <c>appendMedium</c>: adds a medium unless an equal one is there.</summary>
    /// <param name="medium">A media query.</param>
    public virtual partial void AppendMedium(string medium)
    {
        ArgumentNullException.ThrowIfNull(medium);
        List<string> parsed = Split(medium);
        if (parsed.Count != 1 || _queries.Contains(parsed[0]))
        {
            return;
        }

        _queries.Add(parsed[0]);
        _changed?.Invoke();
    }

    /// <summary>Implements <c>deleteMedium</c>.</summary>
    /// <param name="medium">A media query.</param>
    /// <exception cref="DomException"><c>NotFoundError</c> when the list has no such medium.</exception>
    public virtual partial void DeleteMedium(string medium)
    {
        ArgumentNullException.ThrowIfNull(medium);
        List<string> parsed = Split(medium);
        if (parsed.Count != 1 || !_queries.Remove(parsed[0]))
        {
            throw new DomException("The medium is not in the list.", "NotFoundError");
        }

        _changed?.Invoke();
    }
}

public partial class StyleSheet
{
    internal CSSStyleSheet? ParentSheetCore;
    internal string? TitleCore;
    internal string? HrefCore;
    internal MediaList MediaCore = null!;
    internal bool DisabledCore;

    /// <summary>Implements <c>type</c>: always <c>text/css</c>.</summary>
    public virtual partial string Type => "text/css";

    /// <summary>Implements <c>href</c>: the sheet's address, or null for an inline or constructed sheet.</summary>
    public virtual partial string? Href => HrefCore;

    /// <summary>Implements <c>ownerNode</c>: the <c>style</c> or <c>link</c> element, or null.</summary>
    public virtual partial Union<Element, ProcessingInstruction>? OwnerNode => OwnerElementCore is { } e ? new Union<Element, ProcessingInstruction>(e) : default(Union<Element, ProcessingInstruction>?);

    internal Element? OwnerElementCore;

    /// <summary>Implements <c>parentStyleSheet</c>: the sheet that imported this one, or null.</summary>
    public virtual partial CSSStyleSheet? ParentStyleSheet => ParentSheetCore;

    /// <summary>Implements <c>title</c>; null for a sheet whose owner node is in a shadow tree (CSSOM §6.2.1: only sheets of the document tree take part in alternate style sheet sets).</summary>
    public virtual partial string? Title => OwnerElementCore is { } owner && owner.MNode.GetRootNode().Kind == NodeKind.ShadowRoot ? null : TitleCore;

    /// <summary>Implements <c>media</c>: the same live list each time.</summary>
    public virtual partial MediaList Media => MediaCore;

    /// <summary>Implements <c>disabled</c>: a disabled sheet contributes no rules.</summary>
    public virtual partial bool Disabled
    {
        get => DisabledCore;
        set
        {
            if (DisabledCore != value)
            {
                DisabledCore = value;
                (this as CSSStyleSheet)?.DisabledChanged();
            }
        }
    }
}

public partial class CSSStyleSheet
{
    private RuleList _store = null!;
    private CSSRuleList? _rulesAlias;
    private ConstructedStyleSheet? _published;
    private long _publishedVersion = -1;

    /// <summary>Bumped on every change to the rules, media or disabled flag.</summary>
    internal long Version;

    /// <summary>True for a sheet made with <c>new CSSStyleSheet()</c>.</summary>
    internal bool IsConstructed;

    /// <summary>The <c>@import</c> rule that loaded this sheet.</summary>
    internal CSSImportRule? OwnerRuleCore;

    /// <summary>The document behaviour the sheet belongs to: where its changes are published and whose media it is evaluated against.</summary>
    internal StyleHost? Host;

    internal RuleList Store
    {
        get
        {
            if (_unread is { } text)
            {
                _unread = null;
                RuleParser.ParseSheet(text, _store, constructed: false);
            }

            return _store;
        }
    }

    // The text of a sheet of the document whose rule objects nothing has asked for. The cascade parses the text itself, and building
    // the objects too costs seconds on pages with large theme sheets.
    private string? _unread;

    // False when the sheet can be known to hold no @import without building its rules.
    internal bool MayImport => _unread is not { } text || text.Contains("@import", StringComparison.OrdinalIgnoreCase) || text.Contains("@\\", StringComparison.Ordinal);

    internal MediaFeatures Features => Host?.Features ?? MediaFeatures.Default;

    /// <summary>The style host the sheet's constructor document uses (set for a constructed sheet).</summary>
    internal StyleHost? ConstructorHost;

    private static CSSStyleSheet NewSheet(string media, bool constructed)
    {
        var sheet = new CSSStyleSheet(default(InheritanceToken)) { IsConstructed = constructed };
        sheet._store = new RuleList(null, sheet);
        sheet.MediaCore = new MediaList(media, sheet.MediaChanged);
        return sheet;
    }

    /// <summary>Makes a sheet owned by a <c>style</c> or <c>link</c> element, with its rules parsed from <paramref name="text"/>.</summary>
    internal static CSSStyleSheet CreateOwned(StyleHost host, Element? owner, string text, string media, string? href, string? title)
    {
        CSSStyleSheet sheet = NewSheet(media, constructed: false);
        sheet.Host = host;
        sheet.OwnerElementCore = owner;
        sheet.HrefCore = href;
        sheet.TitleCore = title;
        sheet._originClean = href is null || !host.IsOpaqueSheet(href);
        sheet._unread = text;
        return sheet;
    }

    private partial void Construct(CSSStyleSheetInit? options)
    {
        CSSStyleSheet self = this;
        self._store = new RuleList(null, self);
        string media = options is null ? string.Empty : options.Media.Is1 ? options.Media.As1().MediaText : options.Media.As2();
        self.MediaCore = new MediaList(media, self.MediaChanged);
        self.IsConstructed = true;
        self.DisabledCore = options?.Disabled ?? false;
        self.ConstructorHost = DomHost.Current?.Styles;
        self.Host = self.ConstructorHost;
        if (options?.BaseURL is { } baseUrl && !Uri.TryCreate(baseUrl, UriKind.Absolute, out _))
        {
            throw new DomException("The baseURL is not a valid URL.", "NotAllowedError");
        }

        self.HrefCore = null;
    }

    /// <summary>Implements <c>ownerRule</c>: the <c>@import</c> rule that loaded the sheet, or null.</summary>
    public virtual partial CSSRule? OwnerRule => OwnerRuleCore;

    /// <summary>Implements <c>cssRules</c>: the live rule list, the same object each time.</summary>
    public virtual partial CSSRuleList CssRules => Readable().View;

    private bool _originClean = true;

    private RuleList Readable() => _originClean ? Store : throw new DomException("The rules of a cross-origin style sheet cannot be accessed.", "SecurityError");

    /// <summary>Implements the legacy <c>rules</c>: the same list as <see cref="CssRules"/>.</summary>
    public virtual partial CSSRuleList Rules => _originClean && _rulesAlias is { } rules ? rules : _rulesAlias = Readable().View;

    /// <summary>Implements <c>insertRule</c> (CSSOM §6.2.2).</summary>
    /// <param name="rule">The rule text.</param>
    /// <param name="index">Where to insert; not more than the number of rules.</param>
    /// <exception cref="DomException"><c>SyntaxError</c>, <c>IndexSizeError</c>, <c>HierarchyRequestError</c> or <c>InvalidStateError</c>.</exception>
    public virtual partial uint InsertRule(string rule, uint index) => RuleParser.InsertRule(rule, index, Readable(), null, IsConstructed);

    /// <summary>Implements <c>deleteRule</c> (CSSOM §6.2.2).</summary>
    /// <param name="index">The rule's index.</param>
    /// <exception cref="DomException"><c>IndexSizeError</c>.</exception>
    public virtual partial void DeleteRule(uint index) => RuleParser.DeleteRule(index, Readable(), null);

    /// <summary>
    /// Implements <c>replace</c> (CSSOM §6.2.2): replaces the rules of a constructed sheet. <c>@import</c> rules in the text are ignored (the
    /// sheet cannot load others), so the work finishes at once and the returned task is already complete.
    /// </summary>
    /// <param name="text">The new style sheet text.</param>
    /// <returns>A task for this sheet; faulted with <c>NotAllowedError</c> when the sheet is not constructed.</returns>
    public virtual partial Task<CSSStyleSheet> Replace(string text)
    {
        try
        {
            ReplaceSync(text);
            return Task.FromResult(this);
        }
        catch (DomException e)
        {
            return Task.FromException<CSSStyleSheet>(e);
        }
    }

    /// <summary>Implements <c>replaceSync</c> (CSSOM §6.2.2): replaces the rules of a constructed sheet; <c>@import</c> rules are dropped.</summary>
    /// <param name="text">The new style sheet text.</param>
    /// <exception cref="DomException"><c>NotAllowedError</c> when the sheet is not constructed.</exception>
    public virtual partial void ReplaceSync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!IsConstructed)
        {
            throw new DomException("Only a constructed style sheet can be replaced.", "NotAllowedError");
        }

        if (text.Length > CssStrings.MaxTextLength)
        {
            throw new DomException("The style sheet text is too large.", "NotAllowedError");
        }

        _store.Clear();
        RuleParser.ParseSheet(text, _store, constructed: true);
        RulesChanged();
    }

    /// <summary>Implements the legacy <c>addRule</c> (CSSOM §6.2.2): <c>insertRule(selector + "{" + style + "}", index)</c>; returns -1.</summary>
    /// <param name="selector">The selector text.</param>
    /// <param name="style">The declarations.</param>
    /// <param name="index">The position; the end when null.</param>
    public virtual partial int AddRule(string selector, string style, uint? index)
    {
        InsertRule(selector + " { " + style + " }", index ?? (uint)Store.Items.Count);
        return -1;
    }

    /// <summary>Implements the legacy <c>removeRule</c>.</summary>
    /// <param name="index">The rule's index.</param>
    public virtual partial void RemoveRule(uint index) => DeleteRule(index);

    private void MediaChanged() => RulesChanged();

    internal void DisabledChanged() => RulesChanged();

    /// <summary>The rules changed (or the media, or the disabled flag): the cascade must see the new text.</summary>
    internal void RulesChanged()
    {
        Version++;
        Host?.SheetChanged(this);
    }

    /// <summary>The sheet's serialization: its rules, one per line.</summary>
    internal string Serialize()
    {
        var sb = new StringBuilder();
        foreach (CSSRule r in Store.Items)
        {
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            r.Write(sb, 0);
        }

        return sb.ToString();
    }

    /// <summary>The sheet as the cascade takes a constructed sheet: its serialized text with the media and disabled flag.</summary>
    internal ConstructedStyleSheet AsConstructed()
    {
        if (_published is null || _publishedVersion != Version)
        {
            string media = MediaCore.MediaText;
            string? mediaText = media.Length == 0 ? null : media;
            // A wrapper of a stand-in keeps the stand-in's key, so the sheet that arrives later replaces it even after script changed it.
            _published = _standIn is null
                ? ConstructedStyleSheet.Create(Serialize(), mediaText, DisabledCore)
                : _standIn.ReplaceSync(Serialize()).WithMedia(mediaText).WithDisabled(DisabledCore);
            _publishedVersion = Version;
            s_wrappers.AddOrUpdate(_published, this);
        }

        return _published;
    }

    // The style sheet object behind each constructed sheet the cascade holds: the list a script reads from adoptedStyleSheets is made from
    // the cascade's list, which a declarative shadow root may have filled, so each constructed sheet must lead back to its object.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ConstructedStyleSheet, CSSStyleSheet> s_wrappers = new();

    private ConstructedStyleSheet? _standIn;

    /// <summary>The style sheet object for a constructed sheet found in an adopted list: the one that made it, or a new object over a sheet adopted declaratively.</summary>
    internal static CSSStyleSheet WrapConstructed(StyleHost host, ConstructedStyleSheet constructed)
    {
        if (s_wrappers.TryGetValue(constructed, out CSSStyleSheet? known))
        {
            return known;
        }

        CSSStyleSheet sheet = NewSheet(constructed.Media ?? string.Empty, constructed: true);
        sheet.ConstructorHost = host;
        sheet.Host = host;
        sheet.DisabledCore = constructed.Disabled;
        if (constructed.Text.Length > 0)
        {
            sheet.ReplaceSync(constructed.Text);
        }

        sheet._standIn = constructed.PendingKey is null ? null : constructed;
        sheet._published = constructed;
        sheet._publishedVersion = sheet.Version;
        s_wrappers.AddOrUpdate(constructed, sheet);
        return sheet;
    }
}

public partial class StyleSheetList
{
    private Func<IReadOnlyList<CSSStyleSheet>>? _source;

    internal StyleSheetList(Func<IReadOnlyList<CSSStyleSheet>> source)
        : this()
    {
        _source = source;
    }

    /// <summary>Implements <c>length</c>: the number of sheets now in the list.</summary>
    public virtual partial uint Length => (uint)(_source?.Invoke().Count ?? 0);

    /// <summary>Implements <c>item</c>: the sheet at <paramref name="index"/>, or null.</summary>
    /// <param name="index">Zero-based index.</param>
    public virtual partial CSSStyleSheet? Item(uint index)
    {
        IReadOnlyList<CSSStyleSheet>? list = _source?.Invoke();
        return list is not null && index < list.Count ? list[(int)index] : null;
    }
}
