using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneWebRuntime.Dom;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
using Node = RecursiveAI.OneWebRuntime.Dom.Node;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The rendered text collection steps of HTML §3.2.7 (<c>innerText</c> getter), evaluated over computed styles: whether an element is
/// rendered is read from <c>display</c> up the ancestor chain, line breaks come from block-level boxes, <c>br</c>, <c>p</c> and table
/// parts, and text goes through the CSS white-space and text-transform rules the specification names.
/// </summary>
internal static class InnerTextCollection
{
    private enum Kind
    {
        Text,
        Count,

        /// <summary>A <c>br</c>: the string LF, which also ends the line, so collapsible space before it goes.</summary>
        LineBreak,

        /// <summary>An atomic inline (image, input, inline-block...): gives no text but separates white space on its two sides.</summary>
        Atomic,

        /// <summary>The start of the content of an inline-level block container: a line start inside, an atomic inline outside.</summary>
        BoundaryStart,

        /// <summary>The end of such content.</summary>
        BoundaryEnd,
    }

    // One item of the list the steps build: a string, or a required line break count (Text is null then).
    private readonly struct Item
    {
        public Item(string text, bool collapsible)
        {
            Text = text;
            Count = 0;
            Collapsible = collapsible;
            Kind = Kind.Text;
        }

        public Item(int count)
        {
            Text = null;
            Count = count;
            Collapsible = false;
            Kind = Kind.Count;
        }

        public Item(Kind kind)
        {
            Text = kind == Kind.LineBreak ? "\n" : null;
            Count = 0;
            Collapsible = false;
            Kind = kind;
        }

        public Kind Kind { get; }

        public string? Text { get; }

        public int Count { get; }

        /// <summary>The string came from collapsing white space, so a trailing space of it may still be removed or absorbed.</summary>
        public bool Collapsible { get; }
    }

    /// <summary>The <c>innerText</c> getter's collection for <paramref name="element"/>, or null when the element is not being rendered (the caller then returns the text content).</summary>
    public static string? Collect(Element element)
    {
        // HTML §3.2.7 innerText getter, step 1: not being rendered -> textContent.
        if (!HasBox(element))
        {
            return null;
        }

        var raw = new List<Item>();
        CollectRendered(element, raw);

        // CSS Text white-space collapsing across the text boxes: a collapsible space at the start of a line, or after another one, goes,
        // and so does one at the end of a line. Atomic inlines and inline-level block containers separate the two sides.
        var results = new List<Item>();
        bool absorb = true;
        int pending = -1;
        void StripPending()
        {
            if (pending >= 0)
            {
                string t = results[pending].Text!;
                results[pending] = new Item(t[..^1], true);
                pending = -1;
            }
        }

        foreach (var item in raw)
        {
            switch (item.Kind)
            {
                case Kind.Text when item.Collapsible:
                {
                    string t = item.Text!;
                    if (absorb && t.Length > 0 && t[0] == ' ')
                    {
                        t = t[1..];
                    }

                    if (t.Length == 0)
                    {
                        break;
                    }

                    results.Add(new Item(t, true));
                    absorb = t[^1] == ' ';
                    pending = absorb ? results.Count - 1 : -1;
                    break;
                }

                case Kind.Text:
                    results.Add(item);
                    absorb = false;
                    pending = -1;
                    break;
                case Kind.Count:
                    StripPending();
                    results.Add(item);
                    absorb = true;
                    break;
                case Kind.LineBreak:
                    StripPending();
                    results.Add(new Item("\n", false));
                    absorb = true;
                    break;
                case Kind.BoundaryStart:
                    pending = -1;
                    absorb = true;
                    break;
                case Kind.BoundaryEnd:
                    StripPending();
                    absorb = false;
                    break;
                default:
                    pending = -1;
                    absorb = false;
                    break;
            }
        }

        StripPending();

        // Steps 3-6: drop empty strings, merge and trim line break runs, turn the rest into LF runs.
        results.RemoveAll(i => i.Text is { Length: 0 });
        var merged = new List<Item>();
        foreach (var item in results)
        {
            if (merged.Count > 0 && merged[^1].Text is null && item.Text is null)
            {
                merged[^1] = new Item(Math.Max(merged[^1].Count, item.Count));
            }
            else
            {
                merged.Add(item);
            }
        }

        while (merged.Count > 0 && merged[0].Text is null)
        {
            merged.RemoveAt(0);
        }

        while (merged.Count > 0 && merged[^1].Text is null)
        {
            merged.RemoveAt(merged.Count - 1);
        }

        var sb = new StringBuilder();
        foreach (var item in merged)
        {
            if (item.Text is { } t)
            {
                sb.Append(t);
            }
            else
            {
                sb.Append('\n', item.Count);
            }
        }

        return sb.ToString();
    }

    private static ComputedStyle? StyleOf(Element e) => e.Ctx.Styles.GetComputedStyle(e, null);

    private static string Prop(ComputedStyle s, string name) => s.GetPropertyValue(name).Trim();

    /// <summary>Whether the element is being rendered for the getter: connected, and <c>display</c> is not none on it or an ancestor (an element with <c>display: contents</c> has no box but its content is laid out, so it counts).</summary>
    private static bool HasBox(Element e)
    {
        var style = StyleOf(e);
        if (style is null || Prop(style, "display") == "none")
        {
            return false;
        }

        return ChainRendered(e.ParentElement);
    }

    private static bool ChainRendered(Element? e)
    {
        for (; e is not null; e = e.ParentElement)
        {
            var s = StyleOf(e);
            if (s is null || Prop(s, "display") == "none")
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsBlockLevel(string display)
    {
        if (display.StartsWith("inline", StringComparison.Ordinal))
        {
            return false;
        }

        if (display.StartsWith("block ", StringComparison.Ordinal))
        {
            return true;
        }

        return display is "block" or "flex" or "grid" or "table" or "list-item" or "flow-root" or "table-caption" or "-webkit-box" or "flow list-item";
    }

    private static bool IsInlineBlockContainer(string display) => display is "inline-block" or "inline-flex" or "inline-grid" or "inline-table" or "inline flow-root" or "inline-flow-root" or "inline flex" or "inline grid" or "inline table";

    private static bool IsFlexOrGrid(string display) => display is "flex" or "grid" or "inline-flex" or "inline-grid";

    private static bool IsTablePart(string display) => display is "table" or "inline-table" or "table-row-group" or "table-header-group" or "table-footer-group" or "table-row" or "table-column" or "table-column-group";

    // CSS Display 3 blockification: floated and absolutely positioned boxes and the items of flex and grid containers are block-level.
    private static string Blockified(Element el, ComputedStyle style, string display)
    {
        bool blockify = Prop(style, "float") is not ("none" or "") || Prop(style, "position") is "absolute" or "fixed";
        if (!blockify && el.ParentElement is { } parent && StyleOf(parent) is { } ps && IsFlexOrGrid(Prop(ps, "display")))
        {
            blockify = true;
        }

        if (!blockify)
        {
            return display;
        }

        return display switch
        {
            "inline" or "inline-block" or "inline flow-root" or "inline-flow-root" => "block",
            "inline-table" => "table",
            "inline-flex" => "flex",
            "inline-grid" => "grid",
            _ => display,
        };
    }

    private static bool ContentsIgnored(Element el) =>
        el is HTMLTextAreaElement or HTMLIFrameElement or HTMLVideoElement or HTMLAudioElement or HTMLCanvasElement or HTMLObjectElement or HTMLImageElement
        || el.LocalName is "noscript" or "br" or "input" or "embed";

    private static bool IsReplacedInline(Element el) =>
        el is HTMLTextAreaElement or HTMLIFrameElement or HTMLVideoElement or HTMLAudioElement or HTMLCanvasElement or HTMLObjectElement or HTMLImageElement or HTMLInputElement
        || el.LocalName is "embed" or "svg" or "select";

    // An element whose steps wait for those of its children.
    private sealed class Open(Element element, ComputedStyle? style, string display, List<Item> items)
    {
        public Element Element { get; } = element;

        public ComputedStyle? Style { get; } = style;

        public string Display { get; } = display;

        // Where the element's own strings go once its children have given theirs.
        public List<Item> Into { get; } = items;

        public List<Item> Items { get; } = [];

        // The next child to look at; null when there is none left, or the element's content is not text.
        public Node? Next { get; set; } = ContentsIgnored(element) ? null : element.FirstChild;

        public bool SummarySeen { get; set; }
    }

    // Step 1: the rendered text of each child, in tree order. A page chooses how deeply it nests, so the tree is walked with a stack
    // of our own.
    private static void CollectRendered(Element root, List<Item> into)
    {
        var open = new Stack<Open>();
        open.Push(new Open(root, null, string.Empty, into));
        while (open.TryPeek(out Open? top))
        {
            if (NextChild(top) is { } child)
            {
                if (Rendered(child, top.Items) is { } element)
                {
                    open.Push(element);
                }
            }
            else
            {
                open.Pop();
                if (open.Count == 0)
                {
                    top.Into.AddRange(top.Items);
                }
                else
                {
                    Close(top);
                }
            }
        }
    }

    // The children of elements whose content is not text are skipped.
    private static Node? NextChild(Open parent)
    {
        while (parent.Next is { } c)
        {
            parent.Next = c.NextSibling;
            if (parent.Element is HTMLDetailsElement && !parent.Element.HasAttribute("open"))
            {
                // The content of a closed details is not rendered; only its first summary is.
                if (c is Element ce && ce.LocalName == "summary" && !parent.SummarySeen)
                {
                    parent.SummarySeen = true;
                }
                else
                {
                    continue;
                }
            }

            if (parent.Element is HTMLSelectElement && c is not (HTMLOptionElement or HTMLOptGroupElement))
            {
                continue;
            }

            return c;
        }

        return null;
    }

    // HTML §3.2.7 rendered text collection steps. A text node is done at once; an element is handed back for its children to be
    // collected first.
    private static Open? Rendered(Node node, List<Item> items)
    {
        // Step 4: a text node contributes the text of its boxes, processed by the CSS rules.
        if (node is Text text)
        {
            var parent = text.ParentElement;
            if (parent is null || !ChainRendered(parent))
            {
                return null;
            }

            var ps = StyleOf(parent);
            if (ps is null || Prop(ps, "visibility") != "visible")
            {
                return null;
            }

            string pd = Prop(ps, "display");
            if ((IsTablePart(pd) || IsFlexOrGrid(pd)) && IsWhiteSpaceOnly(text.Data))
            {
                // White space between table parts or between flex and grid items has no box.
                return null;
            }

            ProcessText(text.Data, ps, items);
            return null;
        }

        if (node is not Element el)
        {
            return null;
        }

        var style = StyleOf(el);
        if (style is null)
        {
            return null;
        }

        string display = Prop(style, "display");
        if (display == "none")
        {
            return null;
        }

        if (el.NamespaceURI == "http://www.w3.org/2000/svg" && el.LocalName is "defs" or "stop" or "style" or "title" or "desc" or "metadata" or "clipPath" or "mask" or "symbol" or "pattern" or "marker" or "linearGradient" or "radialGradient" or "filter" or "script")
        {
            return null;
        }

        return new Open(el, style, display, items);
    }

    // Steps 2-9 for an element, after its children's.
    private static void Close(Open closed)
    {
        Element el = closed.Element;
        ComputedStyle style = closed.Style!;
        string display = closed.Display;
        List<Item> items = closed.Into;
        List<Item> result = closed.Items;

        // Steps 2-3: not visible, or without a box of its own: only what the children gave.
        if (Prop(style, "visibility") != "visible" || display == "contents")
        {
            items.AddRange(result);
            return;
        }

        // Step 5: br.
        if (el is HTMLBRElement)
        {
            result.Add(new Item(Kind.LineBreak));
        }

        // Steps 6-7: a table cell that is not the last in its row is followed by a tab, a row that is not the last by an LF.
        if (display == "table-cell" && HasFollowingSibling(el, "table-cell"))
        {
            result.Add(new Item("\t", false));
        }

        if (display == "table-row" && HasFollowingSibling(el, "table-row"))
        {
            result.Add(new Item("\n", false));
        }

        string effective = Blockified(el, style, display);
        if (!IsBlockLevel(effective))
        {
            if (IsInlineBlockContainer(effective))
            {
                result.Insert(0, new Item(Kind.BoundaryStart));
                result.Add(new Item(Kind.BoundaryEnd));
            }
            else if (IsReplacedInline(el))
            {
                result.Add(new Item(Kind.Atomic));
            }
        }

        // Step 8: p is set apart by blank lines.
        if (el is HTMLParagraphElement)
        {
            result.Insert(0, new Item(2));
            result.Add(new Item(2));
        }

        // Step 9: block-level boxes by a line break.
        if (IsBlockLevel(effective))
        {
            result.Insert(0, new Item(1));
            result.Add(new Item(1));
        }

        items.AddRange(result);
    }

    private static bool IsWhiteSpaceOnly(string s)
    {
        foreach (char c in s)
        {
            if (c is not (' ' or '\t' or '\n' or '\r' or '\f'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasFollowingSibling(Element el, string display)
    {
        for (Element? n = el.NextElementSibling; n is not null; n = n.NextElementSibling)
        {
            var s = StyleOf(n);
            if (s is not null && Prop(s, "display") == display)
            {
                return true;
            }
        }

        return false;
    }

    // CSS Text 3 white-space processing and text-transform, applied to one text node's data.
    private static void ProcessText(string data, ComputedStyle style, List<Item> items)
    {
        string collapse = Prop(style, "white-space-collapse");
        string transform = Prop(style, "text-transform");
        var sb = new StringBuilder(data.Length);
        bool collapsible = collapse is "collapse" or "preserve-breaks";
        switch (collapse)
        {
            case "preserve":
            case "break-spaces":
                sb.Append(data.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
                break;
            case "preserve-spaces":
                foreach (char c in data)
                {
                    sb.Append(c is '\n' or '\r' ? ' ' : c);
                }

                break;
            case "preserve-breaks":
            {
                // Spaces and tabs collapse, segment breaks stay, and the spaces around a break go.
                var line = new StringBuilder();
                string norm = data.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                var lines = norm.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string l = CollapseSpaces(lines[i]);
                    if (i > 0)
                    {
                        l = l.TrimStart(' ');
                    }

                    if (i < lines.Length - 1)
                    {
                        l = l.TrimEnd(' ');
                    }

                    line.Append(l);
                    if (i < lines.Length - 1)
                    {
                        line.Append('\n');
                    }
                }

                sb.Append(line);
                break;
            }

            default:
            {
                // collapse: segment breaks are white space; spaces around them go first.
                string norm = data.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                var lines = norm.Split('\n');
                var joined = new StringBuilder();
                for (int i = 0; i < lines.Length; i++)
                {
                    string l = lines[i];
                    if (i > 0)
                    {
                        l = l.TrimStart(' ', '\t');
                    }

                    if (i < lines.Length - 1)
                    {
                        l = l.TrimEnd(' ', '\t');
                    }

                    joined.Append(l);
                    if (i < lines.Length - 1)
                    {
                        joined.Append(' ');
                    }
                }

                sb.Append(CollapseSpaces(joined.ToString()));
                break;
            }
        }

        string s = sb.ToString();
        s = transform switch
        {
            "uppercase" => s.ToUpperInvariant().Replace("\u00DF", "SS", StringComparison.Ordinal),
            "lowercase" => s.ToLowerInvariant(),
            "capitalize" => Capitalize(s),
            _ => s,
        };

        if (s.Length == 0)
        {
            return;
        }

        // A preserved line break inside a text node becomes a hard break between strings, not a required count.
        items.Add(new Item(s, collapsible));
    }

    private static string CollapseSpaces(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool lastSpace = false;
        foreach (char c in s)
        {
            if (c is ' ' or '\t')
            {
                if (!lastSpace)
                {
                    sb.Append(' ');
                }

                lastSpace = true;
            }
            else
            {
                sb.Append(c);
                lastSpace = false;
            }
        }

        return sb.ToString();
    }

    private static string Capitalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool start = true;
        foreach (char c in s)
        {
            if (start && char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToUpperInvariant(c));
                start = false;
            }
            else
            {
                sb.Append(c);
                if (!char.IsLetterOrDigit(c) && c != '\'' && c != '_')
                {
                    start = true;
                }
            }
        }

        return sb.ToString();
    }
}
