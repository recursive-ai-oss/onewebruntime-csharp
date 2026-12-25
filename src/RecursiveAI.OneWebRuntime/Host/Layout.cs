using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Cssom;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>A rectangle in CSS pixels. Edges are <see cref="X"/>, <see cref="Y"/>, <see cref="Right"/> and <see cref="Bottom"/>; a size may be zero but not negative.</summary>
/// <param name="X">The left edge.</param>
/// <param name="Y">The top edge.</param>
/// <param name="Width">The width.</param>
/// <param name="Height">The height.</param>
public readonly record struct LayoutRect(double X, double Y, double Width, double Height)
{
    /// <summary>The right edge, <c>X + Width</c>.</summary>
    public double Right => X + Width;

    /// <summary>The bottom edge, <c>Y + Height</c>.</summary>
    public double Bottom => Y + Height;

    /// <summary>The area, <c>Width * Height</c>.</summary>
    public double Area => Width * Height;

    /// <summary>The rectangle moved outward by <paramref name="left"/>, <paramref name="top"/>, <paramref name="right"/> and <paramref name="bottom"/> (inward when negative); the size never goes below zero.</summary>
    public LayoutRect Inflate(double left, double top, double right, double bottom) =>
        new(X - left, Y - top, Math.Max(0, Width + left + right), Math.Max(0, Height + top + bottom));
}

/// <summary>
/// What Resize Observer observes of an element (Resize Observer §3.4 "calculate the observed sizes"): the sizes of its first box in CSS
/// pixels, and the device-pixel content size in device pixels, for a horizontal writing mode.
/// </summary>
/// <param name="HasBox">False for an element without a box or with a non-replaced inline box; every size is then 0.</param>
/// <param name="ContentWidth">Width of the content box.</param>
/// <param name="ContentHeight">Height of the content box.</param>
/// <param name="BorderWidth">Width of the border box.</param>
/// <param name="BorderHeight">Height of the border box.</param>
/// <param name="DeviceContentWidth">Width of the content box in device pixels.</param>
/// <param name="DeviceContentHeight">Height of the content box in device pixels.</param>
/// <param name="ContentLeft">Left padding: the x of the <c>contentRect</c>.</param>
/// <param name="ContentTop">Top padding: the y of the <c>contentRect</c>.</param>
public readonly record struct LayoutResizeObservation(
    bool HasBox,
    double ContentWidth,
    double ContentHeight,
    double BorderWidth,
    double BorderHeight,
    double DeviceContentWidth,
    double DeviceContentHeight,
    double ContentLeft,
    double ContentTop);

/// <summary>One side of an Intersection Observer <c>rootMargin</c> or <c>scrollMargin</c>: a pixel length, or a percentage of the rectangle it grows.</summary>
/// <param name="Value">The number.</param>
/// <param name="IsPercent">True for <c>%</c>, false for <c>px</c>.</param>
public readonly record struct LayoutMarginValue(double Value, bool IsPercent);

/// <summary>A parsed margin: top, right, bottom, left.</summary>
/// <param name="Top">Top.</param>
/// <param name="Right">Right.</param>
/// <param name="Bottom">Bottom.</param>
/// <param name="Left">Left.</param>
public readonly record struct LayoutMargins(LayoutMarginValue Top, LayoutMarginValue Right, LayoutMarginValue Bottom, LayoutMarginValue Left);

/// <summary>The values of an <c>IntersectionObserverEntry</c> (Intersection Observer §3.2.10), in viewport coordinates and CSS pixels.</summary>
/// <param name="TargetRect">The target's bounding box; zero for a target with no box.</param>
/// <param name="RootBounds">The root intersection rectangle with the root margin applied; meaningful only when <paramref name="HasRootBounds"/>.</param>
/// <param name="IntersectionRect">The target clipped by every clipping ancestor and the root; zero when nothing is left.</param>
/// <param name="IsIntersecting">True when something of the target, possibly an edge, is left.</param>
/// <param name="IntersectionRatio">Intersection area over target area, 0 to 1.</param>
/// <param name="HasRootBounds">False when the root has no box (detached or not rendered), so <c>rootBounds</c> is null.</param>
public readonly record struct LayoutIntersection(LayoutRect TargetRect, LayoutRect RootBounds, LayoutRect IntersectionRect, bool IsIntersecting, double IntersectionRatio, bool HasRootBounds);

/// <summary>The options of <c>checkVisibility()</c> (CSSOM View §6).</summary>
/// <param name="CheckOpacity"><c>checkOpacity</c> or <c>opacityProperty</c>: also false when the element or an ancestor has <c>opacity: 0</c>.</param>
/// <param name="CheckVisibilityCss"><c>checkVisibilityCSS</c> or <c>visibilityProperty</c>: also false when <c>visibility</c> is not <c>visible</c>.</param>
/// <param name="ContentVisibilityAuto"><c>contentVisibilityAuto</c>: also false when an ancestor with <c>content-visibility: auto</c> skips its contents.</param>
public readonly record struct LayoutVisibilityOptions(bool CheckOpacity, bool CheckVisibilityCss, bool ContentVisibilityAuto);

/// <summary>
/// The sizes of an element's first CSS box that Resize Observer reports: its border box and the border and padding widths around the
/// content box, in CSS pixels, for a horizontal writing mode.
/// </summary>
/// <param name="BorderWidth">Width of the border box.</param>
/// <param name="BorderHeight">Height of the border box.</param>
/// <param name="BorderLeft">Left border width.</param>
/// <param name="BorderTop">Top border width.</param>
/// <param name="BorderRight">Right border width.</param>
/// <param name="BorderBottom">Bottom border width.</param>
/// <param name="PaddingLeft">Left padding.</param>
/// <param name="PaddingTop">Top padding.</param>
/// <param name="PaddingRight">Right padding.</param>
/// <param name="PaddingBottom">Bottom padding.</param>
public readonly record struct BoxMetrics(
    double BorderWidth,
    double BorderHeight,
    double BorderLeft,
    double BorderTop,
    double BorderRight,
    double BorderBottom,
    double PaddingLeft,
    double PaddingTop,
    double PaddingRight,
    double PaddingBottom)
{
    /// <summary>Width of the content box: the border box less borders and padding, never negative.</summary>
    public double ContentWidth => Math.Max(0, BorderWidth - BorderLeft - BorderRight - PaddingLeft - PaddingRight);

    /// <summary>Height of the content box.</summary>
    public double ContentHeight => Math.Max(0, BorderHeight - BorderTop - BorderBottom - PaddingTop - PaddingBottom);
}

/// <summary>Where <c>scrollIntoView</c> puts the element along one axis (CSSOM View <c>ScrollLogicalPosition</c>).</summary>
public enum ScrollAlignment
{
    /// <summary>The element's start edge meets the scrolling box's start edge.</summary>
    Start,
    /// <summary>The element is centered.</summary>
    Center,
    /// <summary>The element's end edge meets the scrolling box's end edge.</summary>
    End,
    /// <summary>The smaller scroll that makes the element visible; no scroll when it already is.</summary>
    Nearest,
}

/// <summary>
/// What a document asks of layout: the one seam between the web platform APIs and a style and layout engine. A provider answers the
/// CSSOM View queries for one document, in CSS pixels, from the document's current state: every member first brings style and layout up
/// to date for the document's pending edits, as the "update style and layout" step the specification puts in front of each query.
/// </summary>
/// <remarks>
/// <para>A document with no provider (<see cref="WebHost.Layout"/> unset) behaves as a document that is not being rendered: every
/// rectangle and metric is zero, <c>offsetParent</c> is null, point queries find nothing and scrolling does nothing. The web APIs
/// never fail for lack of a provider.</para>
/// <para>Threading: the event-loop thread only. A provider belongs to one document and is disposed with it.</para>
/// </remarks>
public interface ILayoutProvider : IDisposable
{
    /// <summary>Raised when what a query would answer may have changed without an edit to the document: the viewport was resized, the device pixel ratio changed, the host scrolled. The document asks for a rendering update.</summary>
    event Action? Changed;

    /// <summary>The layout viewport width in CSS pixels.</summary>
    double ViewportWidth { get; }

    /// <summary>The layout viewport height in CSS pixels.</summary>
    double ViewportHeight { get; }

    /// <summary>Device pixels per CSS pixel.</summary>
    double DevicePixelRatio { get; }

    /// <summary>The viewport's horizontal scroll offset in CSS pixels.</summary>
    double ViewportScrollX { get; }

    /// <summary>The viewport's vertical scroll offset in CSS pixels.</summary>
    double ViewportScrollY { get; }

    /// <summary>
    /// The viewport's scroll offset in CSS pixels as it stands, without bringing layout up to date: an edit not laid out yet may still
    /// pull it back. Events take their page coordinates from it. The default reads <see cref="ViewportScrollX"/> and <see cref="ViewportScrollY"/>.
    /// </summary>
    (double X, double Y) ScrollOffsetAsShown => (ViewportScrollX, ViewportScrollY);

    /// <summary>
    /// A number that differs whenever a layout query could answer differently than it did at an earlier read: it changes when the document has
    /// edits the layout does not show yet, when layout changed, and when the viewport or a scroll position changed. The document compares it
    /// to decide that a rendering update has observations to make.
    /// </summary>
    long Version { get; }

    // Version, less the frames of animations that changed nothing but transforms and opacity: those move no box in the layout.
    internal long LayoutOnlyVersion => Version;

    // How much of Version comes from frames of animations that changed nothing but transforms and opacity.
    internal long AnimatedFrames => 0;

    /// <summary>Commits the document's pending edits and brings style and layout up to date (HTML "update style and layout"). Does nothing when nothing changed.</summary>
    void UpdateStyleAndLayout();

    /// <summary><c>getClientRects()</c>: the border box of each fragment of the element in the viewport, in tree order; none when the element has no box.</summary>
    /// <param name="element">The element.</param>
    /// <param name="into">Receives the rectangles; it is cleared first.</param>
    void GetClientRects(MutableNode element, List<LayoutRect> into);

    /// <summary>
    /// The rectangles of a range (CSSOM View §10.1 <c>Range.getClientRects()</c>): for each element the range wholly selects, its client rects, and for each
    /// text node it covers, one rectangle per line for the characters inside it; a collapsed range in text gives one rectangle without width. A provider that
    /// cannot answer returns false and the platform reports the rectangles of the selected elements only.
    /// </summary>
    /// <param name="startNode">The range's start container.</param>
    /// <param name="startOffset">The start offset.</param>
    /// <param name="endNode">The range's end container.</param>
    /// <param name="endOffset">The end offset.</param>
    /// <param name="into">Receives the rectangles in the viewport; it is cleared first.</param>
    /// <returns>True when the provider measured the range (an empty result is an answer).</returns>
    bool TryGetRangeClientRects(MutableNode startNode, int startOffset, MutableNode endNode, int endOffset, List<LayoutRect> into)
    {
        into.Clear();
        return false;
    }

    /// <summary><c>getBoundingClientRect()</c>: the union of the client rects, ignoring empty ones unless all are empty; all zero without a box.</summary>
    /// <param name="element">The element.</param>
    LayoutRect GetBoundingClientRect(MutableNode element);

    /// <summary>True when the element generates a CSS box (<c>display</c> is not <c>none</c> or <c>contents</c>, and no ancestor is <c>display: none</c>).</summary>
    /// <param name="element">The element.</param>
    bool HasBox(MutableNode element);

    /// <summary><c>offsetParent</c>; the null node when there is none.</summary>
    /// <param name="element">The element.</param>
    MutableNode OffsetParent(MutableNode element);

    /// <summary><c>offsetLeft</c>, rounded.</summary>
    /// <param name="element">The element.</param>
    int OffsetLeft(MutableNode element);

    /// <summary><c>offsetTop</c>, rounded.</summary>
    /// <param name="element">The element.</param>
    int OffsetTop(MutableNode element);

    /// <summary><c>offsetWidth</c>, rounded.</summary>
    /// <param name="element">The element.</param>
    int OffsetWidth(MutableNode element);

    /// <summary><c>offsetHeight</c>, rounded.</summary>
    /// <param name="element">The element.</param>
    int OffsetHeight(MutableNode element);

    /// <summary><c>clientLeft</c>, rounded.</summary>
    /// <param name="element">The element.</param>
    int ClientLeft(MutableNode element);

    /// <summary><c>clientTop</c>, rounded.</summary>
    /// <param name="element">The element.</param>
    int ClientTop(MutableNode element);

    /// <summary><c>clientWidth</c>, rounded.</summary>
    /// <param name="element">The element.</param>
    int ClientWidth(MutableNode element);

    /// <summary><c>clientHeight</c>, rounded.</summary>
    /// <param name="element">The element.</param>
    int ClientHeight(MutableNode element);

    /// <summary><c>scrollWidth</c>, rounded.</summary>
    /// <param name="element">The element.</param>
    int ScrollWidth(MutableNode element);

    /// <summary><c>scrollHeight</c>, rounded.</summary>
    /// <param name="element">The element.</param>
    int ScrollHeight(MutableNode element);

    /// <summary>The scroll offset <c>scrollLeft</c> reads: the element's, or the viewport's for the root element.</summary>
    /// <param name="element">The element.</param>
    double ScrollLeft(MutableNode element);

    /// <summary>The scroll offset <c>scrollTop</c> reads.</summary>
    /// <param name="element">The element.</param>
    double ScrollTop(MutableNode element);

    /// <summary>Scrolls a scroll container to an offset, clamped to its scrollable range; the root element scrolls the viewport.</summary>
    /// <param name="element">The element.</param>
    /// <param name="left">The horizontal offset.</param>
    /// <param name="top">The vertical offset.</param>
    /// <returns>True when a position changed; false when the element is not a scroll container or was already there.</returns>
    bool ScrollTo(MutableNode element, double left, double top);

    /// <summary>Scrolls the viewport to an offset, clamped to its scrollable range.</summary>
    /// <param name="left">The horizontal offset.</param>
    /// <param name="top">The vertical offset.</param>
    /// <returns>True when the position changed.</returns>
    bool ScrollViewportTo(double left, double top);

    /// <summary>CSSOM View "scroll an element into view": scrolls every scroll container above the element, then the viewport, to put it where the alignments say.</summary>
    /// <param name="element">The element.</param>
    /// <param name="block">Alignment along the block axis.</param>
    /// <param name="inline">Alignment along the inline axis.</param>
    /// <returns>True when any position changed.</returns>
    bool ScrollIntoView(MutableNode element, ScrollAlignment block, ScrollAlignment inline);

    /// <summary>
    /// <c>scrollIntoViewIfNeeded()</c>: as <see cref="ScrollIntoView(MutableNode, ScrollAlignment, ScrollAlignment)"/>, but on each axis of each scrolling box an element wholly in sight stays, one partly
    /// in sight moves the least that shows it, and only one out of sight is aligned as asked. A provider that does not override it moves the least.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="alignment">The alignment of an element that is out of sight, on both axes.</param>
    /// <returns>True when any position changed.</returns>
    bool ScrollIntoViewIfNeeded(MutableNode element, ScrollAlignment alignment) => ScrollIntoView(element, ScrollAlignment.Nearest, ScrollAlignment.Nearest);

    // What script asks for says how the box is to get there: with Smooth, or with Auto where the box's scroll-behavior is smooth, a provider
    // that animates moves it over the following frames. The methods without a behavior, which a host calls for itself, move at once, and so
    // does a provider that does not override these.

    /// <summary><see cref="ScrollTo(MutableNode, double, double)"/> as script asks for it, with its <c>behavior</c>.</summary>
    /// <param name="element">The element.</param>
    /// <param name="left">The horizontal offset.</param>
    /// <param name="top">The vertical offset.</param>
    /// <param name="behavior">Instant, smooth, or what the element's <c>scroll-behavior</c> says.</param>
    /// <returns>True when a position changed or a smooth scroll started.</returns>
    bool ScrollTo(MutableNode element, double left, double top, ScrollBehavior behavior) => ScrollTo(element, left, top);

    /// <summary><see cref="ScrollViewportTo(double, double)"/> as script asks for it.</summary>
    /// <param name="left">The horizontal offset.</param>
    /// <param name="top">The vertical offset.</param>
    /// <param name="behavior">Instant, smooth, or what the root element's <c>scroll-behavior</c> says.</param>
    /// <returns>True when the position changed or a smooth scroll started.</returns>
    bool ScrollViewportTo(double left, double top, ScrollBehavior behavior) => ScrollViewportTo(left, top);

    /// <summary><see cref="ScrollIntoView(MutableNode, ScrollAlignment, ScrollAlignment)"/> as script asks for it.</summary>
    /// <param name="element">The element.</param>
    /// <param name="block">Alignment along the block axis.</param>
    /// <param name="inline">Alignment along the inline axis.</param>
    /// <param name="behavior">Instant, smooth, or what each scrolling box's <c>scroll-behavior</c> says.</param>
    /// <returns>True when any position changed or a smooth scroll started.</returns>
    bool ScrollIntoView(MutableNode element, ScrollAlignment block, ScrollAlignment inline, ScrollBehavior behavior) => ScrollIntoView(element, block, inline);

    /// <summary><see cref="ScrollIntoViewIfNeeded(MutableNode, ScrollAlignment)"/> as script asks for it.</summary>
    /// <param name="element">The element.</param>
    /// <param name="alignment">The alignment of an element that is out of sight.</param>
    /// <param name="behavior">Instant, smooth, or what each scrolling box's <c>scroll-behavior</c> says.</param>
    /// <returns>True when any position changed or a smooth scroll started.</returns>
    bool ScrollIntoViewIfNeeded(MutableNode element, ScrollAlignment alignment, ScrollBehavior behavior) => ScrollIntoViewIfNeeded(element, alignment);

    /// <summary>The border box size and the border and padding widths of the element's first box, or false when it has no such box (not rendered, or an inline box that is not replaced). <c>getBoxQuads</c> uses it for the padding and content boxes.</summary>
    /// <param name="element">The element.</param>
    /// <param name="metrics">Receives the sizes.</param>
    bool TryGetBoxMetrics(MutableNode element, out BoxMetrics metrics);

    /// <summary>The observed sizes of the element for Resize Observer.</summary>
    /// <param name="element">The element.</param>
    /// <param name="observation">Receives the sizes; all zero when there is no box.</param>
    /// <returns>True when the element has a box with a size.</returns>
    bool TryGetResizeObservation(MutableNode element, out LayoutResizeObservation observation);

    /// <summary>Intersection Observer "compute the intersection" for one target: its box clipped by each clipping ancestor (grown by <paramref name="scrollMargin"/>), then by the root and <paramref name="rootMargin"/>.</summary>
    /// <param name="target">The observed element.</param>
    /// <param name="root">The root element, or the null node for the viewport.</param>
    /// <param name="rootMargin">The observer's <c>rootMargin</c>.</param>
    /// <param name="scrollMargin">The observer's <c>scrollMargin</c>.</param>
    /// <param name="result">Receives the entry values.</param>
    /// <returns><see cref="LayoutIntersection.IsIntersecting"/>.</returns>
    bool ComputeIntersection(MutableNode target, MutableNode root, in LayoutMargins rootMargin, in LayoutMargins scrollMargin, out LayoutIntersection result);

    /// <summary><c>checkVisibility()</c> (CSSOM View §6): false without a box or inside <c>content-visibility: hidden</c>, and as the options ask for opacity, <c>visibility</c> and skipped content.</summary>
    /// <param name="element">The element.</param>
    /// <param name="options">The options.</param>
    bool CheckVisibility(MutableNode element, in LayoutVisibilityOptions options);

    /// <summary>CSSOM §9 resolved value of a layout-dependent property (the used value), or null when layout has none and the computed value stands.</summary>
    /// <param name="element">The element.</param>
    /// <param name="pseudoElement">The pseudo-element selector as given to <c>getComputedStyle</c>, or null.</param>
    /// <param name="property">The lower-case property name.</param>
    string? GetResolvedValue(MutableNode element, string? pseudoElement, string property);

    /// <summary>
    /// Fires the <c>scroll</c> and <c>scrollend</c> events that scrolling queued, in the order they were queued, at the targets whose position changed
    /// (CSSOM View §13, HTML "run the scroll steps"). Scrolling never fires events itself: whatever moved a position, a script call or the
    /// host's wheel, waits here for the rendering update.
    /// </summary>
    /// <returns>How many events were fired.</returns>
    int DispatchPendingScrollEvents();

    /// <summary>How many scroll events wait for <see cref="DispatchPendingScrollEvents"/>.</summary>
    int PendingScrollEventCount { get; }

    /// <summary>
    /// <c>elementFromPoint</c> of a document or shadow root (CSSOM View §6.1): the topmost element at a viewport point, retargeted against the root
    /// the query is made on; the null node outside the viewport.
    /// </summary>
    /// <param name="x">Viewport x.</param>
    /// <param name="y">Viewport y.</param>
    /// <param name="root">The shadow root the query is made on; the null node means the document.</param>
    MutableNode ElementFromPoint(double x, double y, MutableNode root);

    /// <summary><c>elementsFromPoint</c>: every element at a viewport point, topmost first.</summary>
    /// <param name="x">Viewport x.</param>
    /// <param name="y">Viewport y.</param>
    /// <param name="into">Receives the elements; it is cleared first.</param>
    void ElementsFromPoint(double x, double y, List<MutableNode> into);

    /// <summary><c>caretPositionFromPoint</c>: the text position under a viewport point.</summary>
    /// <param name="x">Viewport x.</param>
    /// <param name="y">Viewport y.</param>
    /// <param name="node">Receives the node.</param>
    /// <param name="offset">Receives the UTF-16 offset in the node.</param>
    /// <returns>False when the point is outside the viewport or no position exists.</returns>
    bool CaretPositionFromPoint(double x, double y, out MutableNode node, out int offset);
}

/// <summary>Makes the layout provider of a document: the host's choice of style and layout engine, configured with the viewport and the resources it needs.</summary>
public interface ILayoutProviderFactory
{
    /// <summary>Creates the provider that lays out <paramref name="document"/>. Called on the event-loop thread, once per document, when the document first needs layout.</summary>
    /// <remarks>
    /// The engine calls this with <see cref="Hosting.ScriptingContext.Current"/> set to the environment of the document being laid out, whose
    /// policies the layout's reads are held to (<see cref="Hosting.ScriptingContext.CheckLoad"/>).
    /// </remarks>
    /// <param name="document">The document's mutable tree; the provider follows it.</param>
    /// <param name="documentUrl">The document's address, the base of its relative references.</param>
    ILayoutProvider Create(MutableDocument document, Uri documentUrl);

    /// <summary>
    /// Brings the document's media environment up to date with the viewport it will be laid out in, without making a layout. Called on the event-loop
    /// thread while the document has none, when something such as the choice of an image's source depends on the viewport.
    /// </summary>
    /// <param name="document">The document's mutable tree.</param>
    /// <returns>False when only a layout can tell (the default): one is then made.</returns>
    bool TrySyncMedia(MutableDocument document) => false;

    /// <summary>The factory for the documents of one frame, or null when frames have no layout.</summary>
    /// <param name="media">The frame's own media environment, which its layout keeps to its viewport.</param>
    /// <param name="size">The size of the frame element's content box in CSS pixels now: the frame's viewport.</param>
    ILayoutProviderFactory? ForFrame(MediaEnvironment media, Func<(double Width, double Height)> size) => null;
}

/// <summary>What a pointer-capture request did (Pointer Events §10.1 <c>setPointerCapture</c>, §10.2 <c>releasePointerCapture</c>).</summary>
public enum PointerCaptureOutcome : byte
{
    /// <summary>The call took effect.</summary>
    Applied,

    /// <summary>Nothing happened and nothing is wrong: no button is down for the pointer, or the element did not hold the capture.</summary>
    NoEffect,

    /// <summary>The pointer id names no active pointer: script gets a <c>NotFoundError</c>.</summary>
    InvalidPointerId,

    /// <summary>The element is not connected: script gets an <c>InvalidStateError</c>.</summary>
    NotConnected,
}

/// <summary>
/// What a layout provider adds when the same renderer also owns the document's focus, caret and text editing: the document hands
/// focus and the value of text controls to it, so keyboard and pointer input (which the renderer interprets) and script (which the DOM
/// serves) see one state. A provider that does not implement it leaves focus and values to the DOM alone.
/// </summary>
/// <remarks>Threading: the event-loop thread only.</remarks>
public interface IInputLayout
{
    /// <summary>
    /// Moves focus as <c>element.focus(options)</c> does (HTML §6.6.4 focusing steps), firing <c>blur</c>, <c>focusout</c>, <c>focus</c> and
    /// <c>focusin</c> in that order. Nothing happens for an element that is not focusable.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="preventScroll">True to leave scroll positions alone.</param>
    /// <param name="focusVisible">Forces <c>:focus-visible</c> on or off; null lets the heuristics decide.</param>
    void Focus(MutableNode element, bool preventScroll, bool? focusVisible);

    /// <summary>Takes focus away from the focused element (<c>blur()</c>).</summary>
    void Blur();

    /// <summary>
    /// The committed value of a text control as the editing state holds it now, or null when the element is not an editable text control. During an
    /// IME composition it leaves out the preedit (see <see cref="GetValueWithPreedit"/>).
    /// </summary>
    /// <param name="control">An <c>input</c> or <c>textarea</c>.</param>
    string? GetTextValue(MutableNode control);

    /// <summary>True while an IME composition is in progress in the focused control (UI Events §5.7). Default false.</summary>
    bool IsComposing => false;

    /// <summary>
    /// The text a user sees in a control while an IME composition is in progress in it: the committed text with the preedit in place. That is what
    /// <c>value</c> reads during the composition; the control's value as a form submits it stays the committed text until the commit. Default: null.
    /// </summary>
    /// <param name="control">An <c>input</c> or <c>textarea</c>.</param>
    /// <returns>The text, or null when no composition is in progress in the control.</returns>
    string? GetValueWithPreedit(MutableNode control) => null;

    /// <summary>The value the user gave an <c>input type=range</c> by key or pointer (HTML §4.10.5.1.13), as the renderer holds it; null when the element is not a range control or the provider has no model of it. Default: null.</summary>
    /// <param name="control">An <c>input</c> element.</param>
    string? GetRangeValue(MutableNode control) => null;

    /// <summary>Gives an <c>input type=range</c> the value script or a form reset set, so a key or click steps from it (HTML §4.10.5.1.13). Default: nothing.</summary>
    /// <param name="control">An <c>input type=range</c>.</param>
    /// <param name="value">The value as the DOM holds it, a valid floating-point number.</param>
    void SetRangeValue(MutableNode control, string value) { }

    /// <summary>Sets the value of a text control as a script does: no events, the caret goes to the end.</summary>
    /// <param name="control">An <c>input</c> or <c>textarea</c>.</param>
    /// <param name="value">The new value.</param>
    void SetTextValue(MutableNode control, string value);

    /// <summary>The selection of a text control in UTF-16 offsets; false when the element is not an editable text control.</summary>
    /// <param name="control">An <c>input</c> or <c>textarea</c>.</param>
    /// <param name="start">The smaller offset.</param>
    /// <param name="end">The larger offset.</param>
    bool TryGetTextSelection(MutableNode control, out int start, out int end);

    /// <summary>Whether the selection of the focused text control runs backward: its moving end is its start.</summary>
    /// <param name="control">A text field or textarea.</param>
    /// <returns>False for a control that has no focus, and by default.</returns>
    bool IsTextSelectionBackward(MutableNode control) => false;

    /// <summary>
    /// The document's selection as the renderer holds it, which is where typing in an editing host goes (HTML §6.8). A press, a key or an edit moves it.
    /// Default: none.
    /// </summary>
    /// <param name="anchorNode">The node the selection starts in.</param>
    /// <param name="anchorOffset">The offset in it (UTF-16 units in character data, a child index otherwise).</param>
    /// <param name="focusNode">The node it ends in.</param>
    /// <param name="focusOffset">The offset in it.</param>
    /// <returns>False when the renderer holds no selection.</returns>
    bool TryGetDocumentSelection(out MutableNode anchorNode, out int anchorOffset, out MutableNode focusNode, out int focusOffset)
    {
        anchorNode = focusNode = default;
        anchorOffset = focusOffset = 0;
        return false;
    }

    /// <summary>
    /// Gives the renderer the selection the platform holds (<c>Selection</c>), so that it types and deletes there. A null anchor removes the selection.
    /// A point the renderer cannot hold (inside a shadow tree) leaves its selection as it was. Default: nothing.
    /// </summary>
    /// <param name="anchorNode">The node the selection starts in, or the null node for none.</param>
    /// <param name="anchorOffset">The offset in it.</param>
    /// <param name="focusNode">The node it ends in.</param>
    /// <param name="focusOffset">The offset in it.</param>
    void SetDocumentSelection(MutableNode anchorNode, int anchorOffset, MutableNode focusNode, int focusOffset) { }

    /// <summary>Sets the selection of a text control (<c>setSelectionRange</c>). No <c>select</c> event is fired for it: the element queues its own.</summary>
    /// <param name="control">An <c>input</c> or <c>textarea</c>.</param>
    /// <param name="start">The smaller offset.</param>
    /// <param name="end">The larger offset.</param>
    void SetTextSelection(MutableNode control, int start, int end);

    /// <summary>
    /// Script changed which option of a single-selection <c>select</c> is selected (HTML §4.10.7 selectedness): the provider draws the control
    /// with the new option. Default: nothing to draw.
    /// </summary>
    /// <param name="select">The <c>select</c> element.</param>
    /// <param name="selectedIndex">The index of the selected option among its options in tree order, -1 for none.</param>
    void SetSelectedIndex(MutableNode select, int selectedIndex) { }

    /// <summary>
    /// Script changed whether an option of a <c>select</c> with <c>multiple</c> is selected (HTML §4.10.10 <c>option.selected</c>, §4.10.7 selectedness): the
    /// provider draws the list box with the new state. Default: nothing to draw.
    /// </summary>
    /// <param name="option">The <c>option</c> element.</param>
    /// <param name="selected">Its selectedness.</param>
    void SetOptionSelected(MutableNode option, bool selected) { }

    /// <summary>
    /// Whether an <c>option</c> is selected as the provider draws it, which after the user chose in a <c>select</c> is newer than what the
    /// element holds. Default: null, the element's own state stands.
    /// </summary>
    /// <param name="option">The <c>option</c> element.</param>
    /// <returns>Its selectedness, or null when the provider keeps none.</returns>
    bool? IsOptionSelected(MutableNode option) => null;

    /// <summary>Asks for a pointer to be captured by an element (Pointer Events §10.1). Capture takes effect before the pointer's next event. A provider with no pointer model reports no effect.</summary>
    /// <param name="pointerId">The pointer's id; 1 is the mouse.</param>
    /// <param name="element">The element that will capture.</param>
    PointerCaptureOutcome SetPointerCapture(int pointerId, MutableNode element) => PointerCaptureOutcome.InvalidPointerId;

    /// <summary>Releases a capture the element asked for (Pointer Events §10.2).</summary>
    /// <param name="pointerId">The pointer's id.</param>
    /// <param name="element">The element that holds the capture.</param>
    PointerCaptureOutcome ReleasePointerCapture(int pointerId, MutableNode element) => PointerCaptureOutcome.InvalidPointerId;

    /// <summary>Whether the element has, or is about to receive, the pointer's capture (true from <see cref="SetPointerCapture"/> on).</summary>
    /// <param name="pointerId">The pointer's id.</param>
    /// <param name="element">The element.</param>
    bool HasPointerCapture(int pointerId, MutableNode element) => false;

    /// <summary>
    /// Runs an editing command the way <c>document.execCommand</c> does (HTML §6.8.? and the execCommand draft): <c>insertText</c> (with the value),
    /// <c>delete</c>, <c>forwardDelete</c>, <c>insertParagraph</c>, <c>insertLineBreak</c>, <c>selectAll</c>, <c>undo</c> and <c>redo</c>, on the editing
    /// host or text control that holds the selection, firing the same <c>beforeinput</c> and <c>input</c> events the keys do (<c>historyUndo</c> and
    /// <c>historyRedo</c> for the last two). Default: no command is supported.
    /// </summary>
    /// <param name="commandId">The command name, in any case.</param>
    /// <param name="value">The argument of <c>insertText</c>; ignored by the others.</param>
    /// <returns>False when the command is unsupported, nothing is being edited, a listener canceled <c>beforeinput</c> or there was nothing to do.</returns>
    bool ExecCommand(string commandId, string value) => false;

    /// <summary>The window's distance from the screen's origin in CSS pixels, which <c>screenX</c> and <c>screenY</c> add to the viewport position (CSSOM View §4). Default 0; a host sets it from its window's place.</summary>
    double ScreenOffsetX { get => 0; set { } }

    /// <inheritdoc cref="ScreenOffsetX"/>
    double ScreenOffsetY { get => 0; set { } }
}
