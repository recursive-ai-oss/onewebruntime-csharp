using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;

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
    /// A number that differs whenever a layout query could answer differently than it did at an earlier read: it changes when the document has
    /// edits the layout does not show yet, when layout changed, and when the viewport or a scroll position changed. The document compares it
    /// to decide that a rendering update has observations to make.
    /// </summary>
    long Version { get; }

    /// <summary>Commits the document's pending edits and brings style and layout up to date (HTML "update style and layout"). Does nothing when nothing changed.</summary>
    void UpdateStyleAndLayout();

    /// <summary><c>getClientRects()</c>: the border box of each fragment of the element in the viewport, in tree order; none when the element has no box.</summary>
    /// <param name="element">The element.</param>
    /// <param name="into">Receives the rectangles; it is cleared first.</param>
    void GetClientRects(MutableNode element, List<LayoutRect> into);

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

    /// <summary>The border box size and the border and padding widths of the element's first box, or false when it has no such box (not rendered, or an inline box that is not replaced).</summary>
    /// <param name="element">The element.</param>
    /// <param name="metrics">Receives the sizes.</param>
    bool TryGetBoxMetrics(MutableNode element, out BoxMetrics metrics);

    /// <summary>The rectangle, in viewport coordinates, that the element clips its descendants to (its padding box), or false when it does not clip them.</summary>
    /// <param name="element">The element.</param>
    /// <param name="clip">Receives the clip rectangle.</param>
    bool TryGetClip(MutableNode element, out LayoutRect clip);

    /// <summary><c>elementFromPoint</c>: the topmost element at a viewport point; the null node outside the viewport.</summary>
    /// <param name="x">Viewport x.</param>
    /// <param name="y">Viewport y.</param>
    MutableNode ElementFromPoint(double x, double y);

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
    /// <param name="document">The document's mutable tree; the provider follows it.</param>
    /// <param name="documentUrl">The document's address, the base of its relative references.</param>
    ILayoutProvider Create(MutableDocument document, Uri documentUrl);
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

    /// <summary>The value of a text control as the editing state holds it now, or null when the element is not an editable text control.</summary>
    /// <param name="control">An <c>input</c> or <c>textarea</c>.</param>
    string? GetTextValue(MutableNode control);

    /// <summary>Sets the value of a text control as a script does: no events, the caret goes to the end.</summary>
    /// <param name="control">An <c>input</c> or <c>textarea</c>.</param>
    /// <param name="value">The new value.</param>
    void SetTextValue(MutableNode control, string value);

    /// <summary>The selection of a text control in UTF-16 offsets; false when the element is not an editable text control.</summary>
    /// <param name="control">An <c>input</c> or <c>textarea</c>.</param>
    /// <param name="start">The smaller offset.</param>
    /// <param name="end">The larger offset.</param>
    bool TryGetTextSelection(MutableNode control, out int start, out int end);

    /// <summary>Sets the selection of a text control (<c>setSelectionRange</c>).</summary>
    /// <param name="control">An <c>input</c> or <c>textarea</c>.</param>
    /// <param name="start">The smaller offset.</param>
    /// <param name="end">The larger offset.</param>
    void SetTextSelection(MutableNode control, int start, int end);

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

    /// <summary>The window's distance from the screen's origin in CSS pixels, which <c>screenX</c> and <c>screenY</c> add to the viewport position (CSSOM View §4). Default 0; a host sets it from its window's place.</summary>
    double ScreenOffsetX { get => 0; set { } }

    /// <inheritdoc cref="ScreenOffsetX"/>
    double ScreenOffsetY { get => 0; set { } }
}
