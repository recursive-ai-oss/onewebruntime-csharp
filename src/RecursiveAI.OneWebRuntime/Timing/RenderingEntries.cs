using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;

namespace RecursiveAI.OneWebRuntime.Timing;

public partial class PerformancePaintTiming
{
    private double _presented;

    internal static PerformancePaintTiming Make(string name, double at)
    {
        var entry = new PerformancePaintTiming { _presented = at };
        entry.Init(name, at, 0);
        return entry;
    }

    /// <summary>The entry type, <c>paint</c>.</summary>
    public override string EntryType => "paint";

    /// <summary><c>paintTime</c>: the rendering update that first painted it, the entry's start time.</summary>
    public virtual partial double PaintTime => _presented;

    /// <summary><c>presentationTime</c>: not known apart from <see cref="PaintTime"/>, and equal to it.</summary>
    public virtual partial double? PresentationTime => _presented;

    /// <summary><c>toJSON()</c>: the entry's attributes as an object.</summary>
    public override object ToJSON() => new Dictionary<string, object?>
    {
        ["name"] = Name,
        ["entryType"] = EntryType,
        ["startTime"] = StartTime,
        ["duration"] = Duration,
        ["paintTime"] = PaintTime,
        ["presentationTime"] = PresentationTime,
    };
}

public partial class LargestContentfulPaint
{
    private Element? _element;
    private double _rendered;
    private double _loaded;
    private uint _size;
    private string _url = "";

    internal static LargestContentfulPaint Make(Element element, double rendered, double loaded, double size, string url)
    {
        var entry = new LargestContentfulPaint { _element = element, _rendered = rendered, _loaded = loaded, _size = (uint)System.Math.Min(size, uint.MaxValue), _url = url };
        entry.Init("", rendered, 0);
        return entry;
    }

    /// <summary>The entry type, <c>largest-contentful-paint</c>.</summary>
    public override string EntryType => "largest-contentful-paint";

    /// <summary><c>loadTime</c>: when an image's bytes had arrived; 0 for text.</summary>
    public virtual partial double LoadTime => _loaded;

    /// <summary><c>renderTime</c>: the rendering update that painted it.</summary>
    public virtual partial double RenderTime => _rendered;

    /// <summary><c>paintTime</c>: as <see cref="RenderTime"/>.</summary>
    public virtual partial double PaintTime => _rendered;

    /// <summary><c>presentationTime</c>: as <see cref="RenderTime"/>.</summary>
    public virtual partial double? PresentationTime => _rendered;

    /// <summary><c>size</c>: the area painted in the viewport, in CSS pixels.</summary>
    public virtual partial uint Size => _size;

    /// <summary><c>id</c>: the element's id.</summary>
    public virtual partial string Id => _element?.Id ?? "";

    /// <summary><c>url</c>: the image's address; empty for text.</summary>
    public virtual partial string Url => _url;

    /// <summary><c>element</c>: null once it has left the document.</summary>
    public virtual partial Element? Element => _element is { IsConnected: true } ? _element : null;

    /// <summary><c>toJSON()</c>: the entry's attributes as an object.</summary>
    public override object ToJSON() => new Dictionary<string, object?>
    {
        ["name"] = Name,
        ["entryType"] = EntryType,
        ["startTime"] = StartTime,
        ["duration"] = Duration,
        ["size"] = Size,
        ["renderTime"] = RenderTime,
        ["loadTime"] = LoadTime,
        ["id"] = Id,
        ["url"] = Url,
    };
}

public partial class LayoutShift
{
    private double _value;
    private bool _recent;
    private double _lastInput;
    private IReadOnlyList<LayoutShiftAttribution> _sources = [];

    internal static LayoutShift Make(double at, double value, bool recent, double lastInput, IReadOnlyList<LayoutShiftAttribution> sources)
    {
        var entry = new LayoutShift { _value = value, _recent = recent, _lastInput = lastInput, _sources = sources };
        entry.Init("", at, 0);
        return entry;
    }

    /// <summary>The entry type, <c>layout-shift</c>.</summary>
    public override string EntryType => "layout-shift";

    /// <summary><c>value</c>: the share of the viewport that moved times the share of its longer side it moved by.</summary>
    public virtual partial double Value => _value;

    /// <summary><c>hadRecentInput</c>: the user acted in the half second before.</summary>
    public virtual partial bool HadRecentInput => _recent;

    /// <summary><c>lastInputTime</c>: 0 before any input.</summary>
    public virtual partial double LastInputTime => _lastInput;

    /// <summary><c>sources</c>: up to five of the boxes that moved, largest first.</summary>
    public virtual partial IReadOnlyList<LayoutShiftAttribution> Sources => _sources;

    /// <summary><c>toJSON()</c>: the entry's attributes as an object.</summary>
    public override object ToJSON() => new Dictionary<string, object?>
    {
        ["name"] = Name,
        ["entryType"] = EntryType,
        ["startTime"] = StartTime,
        ["duration"] = Duration,
        ["value"] = Value,
        ["hadRecentInput"] = HadRecentInput,
        ["lastInputTime"] = LastInputTime,
    };
}

public partial class LayoutShiftAttribution
{
    private Node? _node;
    private DOMRectReadOnly _previous = null!;
    private DOMRectReadOnly _current = null!;

    internal static LayoutShiftAttribution Make(Node? node, DOMRectReadOnly previous, DOMRectReadOnly current) =>
        new() { _node = node, _previous = previous, _current = current };

    /// <summary><c>node</c>: null once it has left the document.</summary>
    public virtual partial Node? Node => _node is { IsConnected: true } ? _node : null;

    /// <summary><c>previousRect</c>: where it was, inside the viewport.</summary>
    public virtual partial DOMRectReadOnly PreviousRect => _previous;

    /// <summary><c>currentRect</c>: where it is, inside the viewport.</summary>
    public virtual partial DOMRectReadOnly CurrentRect => _current;
}

public partial class PerformanceLongTaskTiming
{
    private IReadOnlyList<TaskAttributionTiming> _attribution = [];

    internal static PerformanceLongTaskTiming Make(double start, double duration)
    {
        var entry = new PerformanceLongTaskTiming { _attribution = [TaskAttributionTiming.Make()] };
        entry.Init("self", start, duration);
        return entry;
    }

    /// <summary>The entry type, <c>longtask</c>.</summary>
    public override string EntryType => "longtask";

    /// <summary><c>attribution</c>: one item, for the window itself.</summary>
    public virtual partial IReadOnlyList<TaskAttributionTiming> Attribution => _attribution;

    /// <summary><c>toJSON()</c>: the entry's attributes as an object.</summary>
    public override object ToJSON() => new Dictionary<string, object?>
    {
        ["name"] = Name,
        ["entryType"] = EntryType,
        ["startTime"] = StartTime,
        ["duration"] = Duration,
        ["attribution"] = Attribution,
    };
}

public partial class TaskAttributionTiming
{
    internal static TaskAttributionTiming Make()
    {
        var entry = new TaskAttributionTiming();
        entry.Init("unknown", 0, 0);
        return entry;
    }

    /// <summary>The entry type, <c>taskattribution</c>.</summary>
    public override string EntryType => "taskattribution";

    /// <summary><c>containerType</c>: <c>window</c>.</summary>
    public virtual partial string ContainerType => "window";

    /// <summary><c>containerSrc</c>: empty.</summary>
    public virtual partial string ContainerSrc => "";

    /// <summary><c>containerId</c>: empty.</summary>
    public virtual partial string ContainerId => "";

    /// <summary><c>containerName</c>: empty.</summary>
    public virtual partial string ContainerName => "";

    /// <summary><c>toJSON()</c>: the entry's attributes as an object.</summary>
    public override object ToJSON() => new Dictionary<string, object?>
    {
        ["name"] = Name,
        ["entryType"] = EntryType,
        ["startTime"] = StartTime,
        ["duration"] = Duration,
        ["containerType"] = ContainerType,
    };
}
