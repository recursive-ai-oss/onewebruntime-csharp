using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Files;

namespace RecursiveAI.OneWebRuntime.Html;

// Small members of HTML that older and analytics scripts still read.

public partial class BarProp
{
    private RecursiveAI.OneWebRuntime.Navigation.Navigable? _window;

    internal static BarProp Make(RecursiveAI.OneWebRuntime.Navigation.Navigable? window) => new() { _window = window };

    /// <summary><c>visible</c> (HTML §7.2.2.5): false in a popup window, one <c>window.open</c>'s features asked to be without the browser's controls.</summary>
    public virtual partial bool Visible => _window?.Top.IsPopup != true;
}

public partial class External
{
    internal static External Make() => new();

    /// <summary><c>AddSearchProvider()</c> does nothing (HTML §16.3).</summary>
    public virtual partial void AddSearchProvider()
    {
    }

    /// <summary><c>IsSearchProviderInstalled()</c> does nothing (HTML §16.3).</summary>
    public virtual partial void IsSearchProviderInstalled()
    {
    }
}

public partial class Window
{
    private BarProp? _locationbar, _menubar, _personalbar, _scrollbars, _statusbar, _toolbar;
    private External? _external;

    /// <summary><c>locationbar</c>.</summary>
    public virtual partial BarProp Locationbar => _locationbar ??= BarProp.Make(Scripting.Navigable);

    /// <summary><c>menubar</c>.</summary>
    public virtual partial BarProp Menubar => _menubar ??= BarProp.Make(Scripting.Navigable);

    /// <summary><c>personalbar</c>.</summary>
    public virtual partial BarProp Personalbar => _personalbar ??= BarProp.Make(Scripting.Navigable);

    /// <summary><c>scrollbars</c>.</summary>
    public virtual partial BarProp Scrollbars => _scrollbars ??= BarProp.Make(Scripting.Navigable);

    /// <summary><c>statusbar</c>.</summary>
    public virtual partial BarProp Statusbar => _statusbar ??= BarProp.Make(Scripting.Navigable);

    /// <summary><c>toolbar</c>.</summary>
    public virtual partial BarProp Toolbar => _toolbar ??= BarProp.Make(Scripting.Navigable);

    /// <summary><c>external</c>.</summary>
    public virtual partial External External => _external ??= External.Make();

    /// <summary><c>clientInformation</c>: the same object as <c>navigator</c>.</summary>
    public virtual partial Navigator ClientInformation => Navigator;
}

public partial class HTMLScriptElement
{
    /// <summary><c>text</c> (HTML §4.12.1): the child text content; setting it replaces the children.</summary>
    protected virtual partial string TextCore { get => ChildText.Of(this); set => TextContent = value; }
}

public partial class HTMLTitleElement
{
    /// <summary><c>text</c> (HTML §4.2.2): the child text content; setting it replaces the children.</summary>
    protected virtual partial string TextCore { get => ChildText.Of(this); set => TextContent = value; }
}

internal static class ChildText
{
    internal static string Of(Node node)
    {
        var text = new System.Text.StringBuilder();
        for (var child = node.MNode.FirstChild; !child.IsNull; child = child.NextSibling)
        {
            if (child.Kind == OneHtml.NodeKind.Text)
            {
                text.Append(child.TextContent);
            }
        }
        return text.ToString();
    }
}

public partial class HTMLStyleElement
{
    /// <summary><c>disabled</c> (HTML §4.2.6): the style sheet's disabled flag; false, and setting does nothing, while there is no sheet.</summary>
    public virtual partial bool Disabled
    {
        get => Sheet?.Disabled ?? false;
        set
        {
            if (Sheet is { } sheet)
            {
                sheet.Disabled = value;
            }
        }
    }
}

public partial class HTMLImageElement
{
    /// <summary><c>x</c> (CSSOM View §10): the image's left edge from the document's origin.</summary>
    public virtual partial int X => (int)Math.Round(GetBoundingClientRect().X + (OwnerDocument?.DocumentElement?.ScrollLeft ?? 0));

    /// <summary><c>y</c> (CSSOM View §10): the image's top edge from the document's origin.</summary>
    public virtual partial int Y => (int)Math.Round(GetBoundingClientRect().Y + (OwnerDocument?.DocumentElement?.ScrollTop ?? 0));
}

public partial class HTMLInputElement
{
    private FileList? _files;

    /// <summary><c>files</c> (HTML §4.10.5.4): the selected files of a file input (none until set), null for other types.</summary>
    public virtual partial FileList? Files
    {
        get => Type == "file" ? _files ??= new FileList([]) : null;
        set
        {
            if (Type == "file" && value is not null)
            {
                _files = value;
            }
        }
    }
}

public partial class HTMLMarqueeElement
{
    /// <summary><c>loop</c>: the <c>loop</c> attribute, -1 without a positive number.</summary>
    protected virtual partial int LoopCore
    {
        get => int.TryParse(GetAttribute("loop"), System.Globalization.CultureInfo.InvariantCulture, out int loop) && loop >= 1 ? loop : -1;
        set => SetAttribute("loop", value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary><c>start()</c>: the text does not scroll, so there is nothing to start.</summary>
    public virtual partial void Start()
    {
    }

    /// <summary><c>stop()</c>: the text does not scroll.</summary>
    public virtual partial void Stop()
    {
    }
}

public partial class PluginArray
{
    internal static PluginArray Empty() => new();

    /// <summary>The number of plugins: 0, there is no plugin and no built-in PDF viewer (HTML §8.9.1.5).</summary>
    public virtual partial uint Length => 0;

    /// <summary><c>refresh()</c> does nothing.</summary>
    public virtual partial void Refresh()
    {
    }

    /// <summary><c>item(index)</c>: null.</summary>
    public virtual partial Plugin? Item(uint index) => null;

    /// <summary><c>namedItem(name)</c>: null.</summary>
    public virtual partial Plugin? NamedItem(string name) => null;
}

public partial class MimeTypeArray
{
    internal static MimeTypeArray Empty() => new();

    /// <summary>The number of MIME types: 0.</summary>
    public virtual partial uint Length => 0;

    /// <summary><c>item(index)</c>: null.</summary>
    public virtual partial MimeType? Item(uint index) => null;

    /// <summary><c>namedItem(name)</c>: null.</summary>
    public virtual partial MimeType? NamedItem(string name) => null;
}

public partial class ScreenOrientation
{
    private Cssom.Screen? _screen;

    internal static ScreenOrientation Make(Cssom.Screen screen)
    {
        var made = new ScreenOrientation { _screen = screen };
        made._told = (made.Type, made.Angle);
        return made;
    }

    private (OrientationType, ushort) _told;

    // True once for each change of what the host says.
    internal bool Turned()
    {
        (OrientationType, ushort) now = (Type, Angle);
        bool turned = now != _told;
        _told = now;
        return turned;
    }

    /// <summary><c>type</c>: the primary orientation of the screen's shape.</summary>
    public virtual partial OrientationType Type =>
        _screen!.HostSettings?.ScreenOrientation ?? (_screen.Height > _screen.Width ? OrientationType.PortraitPrimary : OrientationType.LandscapePrimary);

    /// <summary><c>angle</c>: 0.</summary>
    public virtual partial ushort Angle => _screen!.HostSettings?.ScreenAngle ?? 0;

    /// <summary><c>lock(orientation)</c>: rejects with <c>NotSupportedError</c>, the screen cannot be turned.</summary>
    public virtual partial Task Lock(OrientationLockType orientation) =>
        Task.FromException(WebErrors.Dom("Screen orientation cannot be locked.", "NotSupportedError"));

    /// <summary><c>unlock()</c>: nothing is locked.</summary>
    public virtual partial void Unlock()
    {
    }
}

public partial class HTMLMapElement
{
    private HTMLCollection? _areas;

    /// <summary><c>areas</c> (HTML §4.8.14): the live collection of <c>area</c> descendants.</summary>
    public virtual partial HTMLCollection Areas => _areas ??= LiveHtmlCollection.ForFilter(this, static n => n.LocalName == "area");
}
