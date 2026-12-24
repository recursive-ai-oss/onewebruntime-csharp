using System;
using System.Collections;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;

using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Cssom
{
    /// <summary>
    /// The <c>adoptedStyleSheets</c> array of a document or shadow root (CSSOM §6.2 "adoptedStyleSheets", an <c>ObservableArray</c>): every
    /// change is checked and then handed to the cascade as the new list of constructed sheets, so the change shows in the next commit.
    /// </summary>
    internal sealed class AdoptedList : IList<CSSStyleSheet>
    {
        private readonly StyleHost _host;
        private readonly MutableNode _root;
        private readonly List<CSSStyleSheet> _items = [];
        private ConstructedStyleSheet[] _pushed = [];

        public AdoptedList(StyleHost host, MutableNode root)
        {
            _host = host;
            _root = root;
        }

        // CSSOM "set the adopted style sheets" checks: the sheet must be constructed, and constructed in this document.
        private void Check(CSSStyleSheet sheet)
        {
            ArgumentNullException.ThrowIfNull(sheet);
            if (!sheet.IsConstructed)
            {
                throw new DomException("Only constructed style sheets can be adopted.", "NotAllowedError");
            }

            if (sheet.ConstructorHost is { } home && !ReferenceEquals(home, _host))
            {
                throw new DomException("The style sheet was constructed in another document.", "NotAllowedError");
            }

            sheet.ConstructorHost ??= _host;
            sheet.Host ??= _host;
        }

        /// <summary>
        /// Takes up what the cascade holds when it differs from what this list last handed over: a declarative shadow root adopts sheets by
        /// specifier, and the library swaps a stand-in for the sheet once it arrives.
        /// </summary>
        private void Sync()
        {
            if (_root.IsStale)
            {
                return;
            }

            // The sheet of the fullscreen rendering rules is the engine's, not one the page adopted.
            var current = new List<ConstructedStyleSheet>(_root.AdoptedStyleSheets);
            current.Remove(Html.Fullscreen.Sheet);
            bool same = current.Count == _pushed.Length;
            for (int i = 0; same && i < _pushed.Length; i++)
            {
                same = ReferenceEquals(current[i], _pushed[i]);
            }

            if (same)
            {
                return;
            }

            var next = new ConstructedStyleSheet[current.Count];
            _items.Clear();
            for (int i = 0; i < next.Length; i++)
            {
                next[i] = current[i];
                _items.Add(CSSStyleSheet.WrapConstructed(_host, current[i]));
            }

            _pushed = next;
        }

        /// <summary>Hands the current list to the cascade.</summary>
        public void Push()
        {
            if (_root.IsStale)
            {
                return;
            }

            var sheets = new ConstructedStyleSheet[_items.Count];
            for (int i = 0; i < sheets.Length; i++)
            {
                sheets[i] = _items[i].AsConstructed();
            }

            _pushed = sheets;
            bool fullscreen = false;
            foreach (ConstructedStyleSheet sheet in _root.AdoptedStyleSheets)
            {
                fullscreen |= ReferenceEquals(sheet, Html.Fullscreen.Sheet);
            }

            _root.AdoptedStyleSheets = fullscreen ? [.. sheets, Html.Fullscreen.Sheet] : sheets;
            _host.DomHost.Loop?.NoteWork();
        }

        /// <summary>Replaces the whole list (the attribute setter); nothing changes when a sheet is refused.</summary>
        public void Assign(IEnumerable<CSSStyleSheet> value)
        {
            ArgumentNullException.ThrowIfNull(value);
            Sync();
            var next = new List<CSSStyleSheet>(value);
            foreach (CSSStyleSheet s in next)
            {
                Check(s);
            }

            _items.Clear();
            _items.AddRange(next);
            Push();
        }

        public CSSStyleSheet this[int index]
        {
            get
            {
                Sync();
                return _items[index];
            }
            set
            {
                Sync();
                Check(value);
                _items[index] = value;
                Push();
            }
        }

        public int Count
        {
            get
            {
                Sync();
                return _items.Count;
            }
        }

        public bool IsReadOnly => false;

        public void Add(CSSStyleSheet item)
        {
            Sync();
            Check(item);
            _items.Add(item);
            Push();
        }

        public void Clear()
        {
            Sync();
            _items.Clear();
            Push();
        }

        public bool Contains(CSSStyleSheet item)
        {
            Sync();
            return _items.Contains(item);
        }

        public void CopyTo(CSSStyleSheet[] array, int arrayIndex)
        {
            Sync();
            _items.CopyTo(array, arrayIndex);
        }

        public IEnumerator<CSSStyleSheet> GetEnumerator()
        {
            Sync();
            return _items.GetEnumerator();
        }

        public int IndexOf(CSSStyleSheet item)
        {
            Sync();
            return _items.IndexOf(item);
        }

        public void Insert(int index, CSSStyleSheet item)
        {
            Sync();
            Check(item);
            _items.Insert(index, item);
            Push();
        }

        public bool Remove(CSSStyleSheet item)
        {
            Sync();
            bool removed = _items.Remove(item);
            if (removed)
            {
                Push();
            }

            return removed;
        }

        public void RemoveAt(int index)
        {
            Sync();
            _items.RemoveAt(index);
            Push();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

namespace RecursiveAI.OneWebRuntime.Dom
{
    public partial class Document
    {
        private StyleSheetList? _styleSheets;

        /// <summary>Implements <c>styleSheets</c> (CSSOM §6.2): the sheets of the document's <c>style</c> and <c>link</c> elements in tree order; the same live list each time.</summary>
        public virtual partial StyleSheetList StyleSheets => _styleSheets ??= new StyleSheetList(() => Ctx.Styles.SheetsOf(MNode));

        /// <summary>Implements <c>adoptedStyleSheets</c> (CSSOM §6.2): constructed sheets applied after the document's own, in order. The setter replaces the contents.</summary>
        /// <exception cref="DomException"><c>NotAllowedError</c> for a sheet that is not constructed or was constructed for another document.</exception>
        public virtual partial IList<CSSStyleSheet> AdoptedStyleSheets
        {
            get => Ctx.Styles.AdoptedOf(MNode);
            set => Ctx.Styles.AdoptedOf(MNode).Assign(value);
        }
    }

    public partial class ShadowRoot
    {
        private StyleSheetList? _styleSheets;

        /// <summary>Implements <c>styleSheets</c>: the sheets of the <c>style</c> and <c>link</c> elements in this shadow tree.</summary>
        public virtual partial StyleSheetList StyleSheets => _styleSheets ??= new StyleSheetList(() => Ctx.Styles.SheetsOf(MNode));

        /// <summary>Implements <c>adoptedStyleSheets</c>: constructed sheets applied after the root's own, in order. The setter replaces the contents.</summary>
        /// <exception cref="DomException"><c>NotAllowedError</c> for a sheet that is not constructed or was constructed for another document.</exception>
        public virtual partial IList<CSSStyleSheet> AdoptedStyleSheets
        {
            get => Ctx.Styles.AdoptedOf(MNode);
            set => Ctx.Styles.AdoptedOf(MNode).Assign(value);
        }
    }
}

namespace RecursiveAI.OneWebRuntime.Html
{
    using RecursiveAI.OneWebRuntime.Dom;
    using MediaQueryList = RecursiveAI.OneWebRuntime.Cssom.MediaQueryList;

    public partial class HTMLElement
    {
        private CSSStyleProperties? _inlineStyle;

        /// <summary>Implements <c>style</c> (CSSOM §6.6.3): a declaration block over the <c>style</c> attribute, the same object each time. Reads see attribute changes and writes update the attribute.</summary>
        public virtual partial CSSStyleProperties Style => _inlineStyle ??= new CSSStyleProperties(new InlineBacking(this));
    }

    public partial class HTMLStyleElement
    {
        /// <summary>Implements <c>sheet</c> (CSSOM §6.2.1 <c>LinkStyle</c>): the element's style sheet, or null when it is not connected or has no CSS.</summary>
        public virtual partial CSSStyleSheet? Sheet => Ctx.Styles.SheetOf(MNode);
    }

    public partial class HTMLLinkElement
    {
        /// <summary>Implements <c>sheet</c>: the style sheet a <c>rel=stylesheet</c> link has loaded, or null until it has.</summary>
        public virtual partial CSSStyleSheet? Sheet => Ctx.Styles.SheetOf(MNode);
    }

    public partial class Window
    {
        private Dom.DomHost DocumentHost =>
            _scripting?.Dom ?? throw new InvalidOperationException("This Window has no document.");

        /// <summary>
        /// Implements <c>matchMedia</c> (CSSOM View §4.2): a <c>MediaQueryList</c> for the query, evaluated against the host's media environment.
        /// Its <c>change</c> event fires in the rendering update after the environment changed.
        /// </summary>
        /// <param name="query">A media query list.</param>
        public virtual partial MediaQueryList MatchMedia(string query)
        {
            ArgumentNullException.ThrowIfNull(query);
            return DocumentHost.Styles.MatchMedia(query);
        }

        /// <summary>
        /// Implements <c>getComputedStyle</c> (CSSOM §9): a read-only declaration block of the element's resolved values, live against the
        /// document. The values are those of the latest committed state; pending edits are committed first. An element outside the document,
        /// or a pseudo-element it does not have, gives an empty block.
        /// </summary>
        /// <param name="elt">The element.</param>
        /// <param name="pseudoElt">A pseudo-element selector such as <c>::before</c>, or null.</param>
        public virtual partial CSSStyleProperties GetComputedStyle(Element elt, string? pseudoElt)
        {
            ArgumentNullException.ThrowIfNull(elt);
            return new CSSStyleProperties(new ComputedBacking(elt.Ctx.Styles, elt, pseudoElt));
        }
    }
}
