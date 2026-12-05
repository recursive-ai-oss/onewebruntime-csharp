// The SVG list interfaces (SVG 2 §4.? "List interfaces"): SVGLengthList, SVGNumberList, SVGStringList, SVGPointList and SVGTransformList.
// A list reflects one content attribute: it parses the attribute again when the text changed and writes the attribute after each change.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;

namespace RecursiveAI.OneWebRuntime.Svg;

/// <summary>The shared behaviour of the five list interfaces.</summary>
/// <typeparam name="T">The item type.</typeparam>
internal sealed class SvgListCore<T> : ISvgListOwner where T : class
{
    private readonly SvgAttr _attr;
    private readonly bool _readOnly;
    private readonly Func<string?, List<T>> _parse;
    private readonly Func<List<T>, string> _serialize;
    private readonly Action<T, SvgListCore<T>?> _attach;
    private readonly Func<T, SvgListCore<T>?> _ownerOf;
    private List<T> _items = [];

    public SvgListCore(SvgAttr attr, bool readOnly, Func<string?, List<T>> parse, Func<List<T>, string> serialize, Action<T, SvgListCore<T>?> attach, Func<T, SvgListCore<T>?> ownerOf)
    {
        _attr = attr;
        _readOnly = readOnly;
        _parse = parse;
        _serialize = serialize;
        _attach = attach;
        _ownerOf = ownerOf;
    }

    public bool IsReadOnly => _readOnly;

    public void ItemChanged() => Write();

    private void Write()
    {
        if (_readOnly)
        {
            throw SvgNumbers.ReadOnly();
        }

        _attr.Write(_serialize(_items));
    }

    /// <summary>The items, current with the attribute.</summary>
    public List<T> Items
    {
        get
        {
            if (_attr.TryRefresh(out string? text))
            {
                foreach (T old in _items)
                {
                    _attach(old, null);
                }

                _items = _parse(text);
                foreach (T item in _items)
                {
                    _attach(item, this);
                }
            }

            return _items;
        }
    }

    public uint Count => (uint)Items.Count;

    public void Clear()
    {
        if (_readOnly)
        {
            throw SvgNumbers.ReadOnly();
        }

        foreach (T old in Items)
        {
            _attach(old, null);
        }

        _items = [];
        Write();
    }

    private T Take(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_ownerOf(item) is { } other)
        {
            other.Remove(item);
        }

        return item;
    }

    private void Remove(T item)
    {
        if (_readOnly)
        {
            return;
        }

        if (Items.Remove(item))
        {
            _attach(item, null);
            Write();
        }
    }

    public T Initialize(T item)
    {
        if (_readOnly)
        {
            throw SvgNumbers.ReadOnly();
        }

        Take(item);
        foreach (T old in Items)
        {
            _attach(old, null);
        }

        _items = [item];
        _attach(item, this);
        Write();
        return item;
    }

    public T Get(uint index)
    {
        List<T> items = Items;
        if (index >= items.Count)
        {
            throw SvgNumbers.IndexSize(index);
        }

        return items[(int)index];
    }

    public T Insert(T item, uint index)
    {
        if (_readOnly)
        {
            throw SvgNumbers.ReadOnly();
        }

        Take(item);
        List<T> items = Items;
        if (items.Count >= SvgNumbers.MaxItems)
        {
            throw new DomException("The list is full.", "NotSupportedError");
        }

        int at = (int)Math.Min(index, (uint)items.Count);
        items.Insert(at, item);
        _attach(item, this);
        Write();
        return item;
    }

    public T Replace(T item, uint index)
    {
        if (_readOnly)
        {
            throw SvgNumbers.ReadOnly();
        }

        Take(item);
        List<T> items = Items;
        if (index >= items.Count)
        {
            throw SvgNumbers.IndexSize(index);
        }

        _attach(items[(int)index], null);
        items[(int)index] = item;
        _attach(item, this);
        Write();
        return item;
    }

    public T RemoveAt(uint index)
    {
        if (_readOnly)
        {
            throw SvgNumbers.ReadOnly();
        }

        List<T> items = Items;
        if (index >= items.Count)
        {
            throw SvgNumbers.IndexSize(index);
        }

        T item = items[(int)index];
        items.RemoveAt((int)index);
        _attach(item, null);
        Write();
        return item;
    }

    public T Append(T item) => Insert(item, uint.MaxValue);

    /// <summary>Replaces the list with the parsed items without writing the attribute; used by <c>consolidate()</c> after it wrote its own text.</summary>
    public void Reset(List<T> items)
    {
        foreach (T old in _items)
        {
            _attach(old, null);
        }

        _items = items;
        foreach (T item in _items)
        {
            _attach(item, this);
        }

        Write();
    }
}

public partial class SVGLengthList
{
    private SvgListCore<SVGLength> _core = null!;

    internal SVGLengthList(Element element, string attribute, char axis, bool readOnly) : this()
    {
        _core = new SvgListCore<SVGLength>(
            new SvgAttr(element, attribute, null),
            readOnly,
            text =>
            {
                var list = new List<SVGLength>();
                if (text is null || text.Length > SvgNumbers.MaxText)
                {
                    return list;
                }

                int i = 0;
                SvgNumbers.SkipWs(text, ref i);
                while (i < text.Length)
                {
                    int s = i;
                    while (i < text.Length && text[i] is not (' ' or '\t' or '\n' or '\r' or '\f' or ','))
                    {
                        i++;
                    }

                    if (!SVGLength.TryParse(text[s..i], out double v, out ushort u) || list.Count >= SvgNumbers.MaxItems)
                    {
                        return [];
                    }

                    list.Add(new SVGLength(v, u));
                    SvgNumbers.SkipWsComma(text, ref i);
                }

                return list;
            },
            items =>
            {
                var sb = new StringBuilder();
                foreach (SVGLength l in items)
                {
                    sb.Append(sb.Length == 0 ? string.Empty : " ").Append(l.ValueAsString);
                }

                return sb.ToString();
            },
            (item, owner) =>
            {
                if (owner is null)
                {
                    item.Detach();
                }
                else
                {
                    item.Attach(owner, element, axis);
                }
            },
            item => item.Owner as SvgListCore<SVGLength>);
    }

    /// <summary>Implements <c>length</c>.</summary>
    public virtual partial uint Length => _core.Count;

    /// <summary>Implements <c>numberOfItems</c>.</summary>
    public virtual partial uint NumberOfItems => _core.Count;

    /// <summary>Implements <c>clear()</c>.</summary>
    public virtual partial void Clear() => _core.Clear();

    /// <summary>Implements <c>initialize(newItem)</c>.</summary>
    public virtual partial SVGLength Initialize(SVGLength newItem) => _core.Initialize(newItem);

    /// <summary>Implements <c>getItem(index)</c>.</summary>
    public virtual partial SVGLength GetItem(uint index) => _core.Get(index);

    /// <summary>Implements <c>insertItemBefore(newItem, index)</c>.</summary>
    public virtual partial SVGLength InsertItemBefore(SVGLength newItem, uint index) => _core.Insert(newItem, index);

    /// <summary>Implements <c>replaceItem(newItem, index)</c>.</summary>
    public virtual partial SVGLength ReplaceItem(SVGLength newItem, uint index) => _core.Replace(newItem, index);

    /// <summary>Implements <c>removeItem(index)</c>.</summary>
    public virtual partial SVGLength RemoveItem(uint index) => _core.RemoveAt(index);

    /// <summary>Implements <c>appendItem(newItem)</c>.</summary>
    public virtual partial SVGLength AppendItem(SVGLength newItem) => _core.Append(newItem);
}

public partial class SVGNumberList
{
    private SvgListCore<SVGNumber> _core = null!;

    internal SVGNumberList(Element element, string attribute, bool readOnly) : this()
    {
        _core = new SvgListCore<SVGNumber>(
            new SvgAttr(element, attribute, null),
            readOnly,
            text =>
            {
                var list = new List<SVGNumber>();
                if (text is null || text.Length > SvgNumbers.MaxText)
                {
                    return list;
                }

                int i = 0;
                SvgNumbers.SkipWs(text, ref i);
                while (i < text.Length)
                {
                    if (!SvgNumbers.TryNumber(text, ref i, out double v) || list.Count >= SvgNumbers.MaxItems)
                    {
                        return [];
                    }

                    list.Add(new SVGNumber(v));
                    SvgNumbers.SkipWsComma(text, ref i);
                }

                return list;
            },
            items => string.Join(" ", items.ConvertAll(n => SvgNumbers.Format(n.Number))),
            (item, owner) => item.List = owner,
            item => item.List as SvgListCore<SVGNumber>);
    }

    /// <summary>Implements <c>length</c>.</summary>
    public virtual partial uint Length => _core.Count;

    /// <summary>Implements <c>numberOfItems</c>.</summary>
    public virtual partial uint NumberOfItems => _core.Count;

    /// <summary>Implements <c>clear()</c>.</summary>
    public virtual partial void Clear() => _core.Clear();

    /// <summary>Implements <c>initialize(newItem)</c>.</summary>
    public virtual partial SVGNumber Initialize(SVGNumber newItem) => _core.Initialize(newItem);

    /// <summary>Implements <c>getItem(index)</c>.</summary>
    public virtual partial SVGNumber GetItem(uint index) => _core.Get(index);

    /// <summary>Implements <c>insertItemBefore(newItem, index)</c>.</summary>
    public virtual partial SVGNumber InsertItemBefore(SVGNumber newItem, uint index) => _core.Insert(newItem, index);

    /// <summary>Implements <c>replaceItem(newItem, index)</c>.</summary>
    public virtual partial SVGNumber ReplaceItem(SVGNumber newItem, uint index) => _core.Replace(newItem, index);

    /// <summary>Implements <c>removeItem(index)</c>.</summary>
    public virtual partial SVGNumber RemoveItem(uint index) => _core.RemoveAt(index);

    /// <summary>Implements <c>appendItem(newItem)</c>.</summary>
    public virtual partial SVGNumber AppendItem(SVGNumber newItem) => _core.Append(newItem);
}

public partial class SVGStringList
{
    private SvgListCore<StringBox> _core = null!;

    /// <summary>A string as a list item: strings have no identity, so the list holds a box per item.</summary>
    internal sealed class StringBox(string value)
    {
        public string Value = value;
    }

    internal SVGStringList(Element element, string attribute, bool commaSeparated, bool readOnly) : this()
    {
        _core = new SvgListCore<StringBox>(
            new SvgAttr(element, attribute, null),
            readOnly,
            text => text is null || text.Length > SvgNumbers.MaxText
                ? []
                : [.. text.Split(commaSeparated ? [','] : [' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(SvgNumbers.MaxItems).Select(s => new StringBox(s))],
            items => string.Join(commaSeparated ? ", " : " ", items.ConvertAll(b => b.Value)),
            (_, _) => { },
            _ => null);
    }

    /// <summary>Implements <c>length</c>.</summary>
    public virtual partial uint Length => _core.Count;

    /// <summary>Implements <c>numberOfItems</c>.</summary>
    public virtual partial uint NumberOfItems => _core.Count;

    /// <summary>Implements <c>clear()</c>.</summary>
    public virtual partial void Clear() => _core.Clear();

    /// <summary>Implements <c>initialize(newItem)</c>.</summary>
    public virtual partial string Initialize(string newItem) => _core.Initialize(new StringBox(newItem)).Value;

    /// <summary>Implements <c>getItem(index)</c>.</summary>
    public virtual partial string GetItem(uint index) => _core.Get(index).Value;

    /// <summary>Implements <c>insertItemBefore(newItem, index)</c>.</summary>
    public virtual partial string InsertItemBefore(string newItem, uint index) => _core.Insert(new StringBox(newItem), index).Value;

    /// <summary>Implements <c>replaceItem(newItem, index)</c>.</summary>
    public virtual partial string ReplaceItem(string newItem, uint index) => _core.Replace(new StringBox(newItem), index).Value;

    /// <summary>Implements <c>removeItem(index)</c>.</summary>
    public virtual partial string RemoveItem(uint index) => _core.RemoveAt(index).Value;

    /// <summary>Implements <c>appendItem(newItem)</c>.</summary>
    public virtual partial string AppendItem(string newItem) => _core.Append(new StringBox(newItem)).Value;
}

public partial class SVGPointList
{
    private SvgListCore<DOMPoint> _core = null!;

    internal SVGPointList(Element element, string attribute, bool readOnly) : this()
    {
        // The items are points of the Geometry Interfaces module, which carry no link to the list: changing a point does not change the
        // attribute; the list's own methods do.
        _core = new SvgListCore<DOMPoint>(
            new SvgAttr(element, attribute, null),
            readOnly,
            text =>
            {
                var list = new List<DOMPoint>();
                if (text is null || text.Length > SvgNumbers.MaxText)
                {
                    return list;
                }

                int i = 0;
                SvgNumbers.SkipWs(text, ref i);
                while (i < text.Length)
                {
                    if (!SvgNumbers.TryNumber(text, ref i, out double x))
                    {
                        break;
                    }

                    SvgNumbers.SkipWsComma(text, ref i);
                    if (!SvgNumbers.TryNumber(text, ref i, out double y) || list.Count >= SvgNumbers.MaxItems)
                    {
                        // SVG 2 §9.? points: an odd trailing number is an error; the points before it stay.
                        break;
                    }

                    list.Add(new DOMPoint(x, y));
                    SvgNumbers.SkipWsComma(text, ref i);
                }

                return list;
            },
            items => string.Join(" ", items.ConvertAll(p => SvgNumbers.Format(p.X) + "," + SvgNumbers.Format(p.Y))),
            (_, _) => { },
            _ => null);
    }

    /// <summary>The points as pairs.</summary>
    internal List<(double X, double Y)> Pairs() => _core.Items.ConvertAll(p => (p.X, p.Y));

    /// <summary>Implements <c>length</c>.</summary>
    public virtual partial uint Length => _core.Count;

    /// <summary>Implements <c>numberOfItems</c>.</summary>
    public virtual partial uint NumberOfItems => _core.Count;

    /// <summary>Implements <c>clear()</c>.</summary>
    public virtual partial void Clear() => _core.Clear();

    /// <summary>Implements <c>initialize(newItem)</c>.</summary>
    public virtual partial DOMPoint Initialize(DOMPoint newItem) => _core.Initialize(newItem);

    /// <summary>Implements <c>getItem(index)</c>.</summary>
    public virtual partial DOMPoint GetItem(uint index) => _core.Get(index);

    /// <summary>Implements <c>insertItemBefore(newItem, index)</c>.</summary>
    public virtual partial DOMPoint InsertItemBefore(DOMPoint newItem, uint index) => _core.Insert(newItem, index);

    /// <summary>Implements <c>replaceItem(newItem, index)</c>.</summary>
    public virtual partial DOMPoint ReplaceItem(DOMPoint newItem, uint index) => _core.Replace(newItem, index);

    /// <summary>Implements <c>removeItem(index)</c>.</summary>
    public virtual partial DOMPoint RemoveItem(uint index) => _core.RemoveAt(index);

    /// <summary>Implements <c>appendItem(newItem)</c>.</summary>
    public virtual partial DOMPoint AppendItem(DOMPoint newItem) => _core.Append(newItem);
}

public partial class SVGTransformList
{
    private SvgListCore<SVGTransform> _core = null!;

    internal SVGTransformList(Element element, string attribute, bool readOnly) : this()
    {
        _core = new SvgListCore<SVGTransform>(
            new SvgAttr(element, attribute, null),
            readOnly,
            SVGTransform.ParseList,
            SVGTransform.SerializeList,
            (item, owner) => item.List = owner,
            item => item.List as SvgListCore<SVGTransform>);
    }

    /// <summary>The matrix of the whole list: the items multiplied in order.</summary>
    internal SvgMatrix Total()
    {
        SvgMatrix m = SvgMatrix.Identity;
        foreach (SVGTransform t in _core.Items)
        {
            m = m.Multiply(t.M);
        }

        return m;
    }

    /// <summary>Implements <c>length</c>.</summary>
    public virtual partial uint Length => _core.Count;

    /// <summary>Implements <c>numberOfItems</c>.</summary>
    public virtual partial uint NumberOfItems => _core.Count;

    /// <summary>Implements <c>clear()</c>.</summary>
    public virtual partial void Clear() => _core.Clear();

    /// <summary>Implements <c>initialize(newItem)</c>.</summary>
    public virtual partial SVGTransform Initialize(SVGTransform newItem) => _core.Initialize(newItem);

    /// <summary>Implements <c>getItem(index)</c>.</summary>
    public virtual partial SVGTransform GetItem(uint index) => _core.Get(index);

    /// <summary>Implements <c>insertItemBefore(newItem, index)</c>.</summary>
    public virtual partial SVGTransform InsertItemBefore(SVGTransform newItem, uint index) => _core.Insert(newItem, index);

    /// <summary>Implements <c>replaceItem(newItem, index)</c>.</summary>
    public virtual partial SVGTransform ReplaceItem(SVGTransform newItem, uint index) => _core.Replace(newItem, index);

    /// <summary>Implements <c>removeItem(index)</c>.</summary>
    public virtual partial SVGTransform RemoveItem(uint index) => _core.RemoveAt(index);

    /// <summary>Implements <c>appendItem(newItem)</c>.</summary>
    public virtual partial SVGTransform AppendItem(SVGTransform newItem) => _core.Append(newItem);

    /// <summary>Implements <c>createSVGTransformFromMatrix(matrix)</c>: a free transform of type matrix.</summary>
    public virtual partial SVGTransform CreateSVGTransformFromMatrix(DOMMatrix2DInit? matrix) => new(SvgMatrix.FromInit(matrix));

    /// <summary>
    /// Implements <c>consolidate()</c>: replaces the list with one matrix transform that has the same effect and returns it; null for an empty
    /// list. The attribute is rewritten as that matrix.
    /// </summary>
    public virtual partial SVGTransform? Consolidate()
    {
        if (_core.IsReadOnly)
        {
            throw SvgNumbers.ReadOnly();
        }

        if (_core.Items.Count == 0)
        {
            return null;
        }

        var one = new SVGTransform(Total());
        _core.Reset([one]);
        return one;
    }
}
