namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// Implemented by a layout provider that stamps input events itself: it is told the host clock's monotonic reading at the document's time
/// origin (High Resolution Time §4), so the stamps it gives events are relative to it like <c>performance.now()</c> (DOM §2.2 <c>timeStamp</c>).
/// </summary>
internal interface ITimeOriginSink
{
    /// <summary>The monotonic reading of the host clock when the document's environment was created.</summary>
    double TimeOriginMonotonic { set; }
}

// A layout that host-wide objects hold on to; told when its document is unloaded.
internal interface IDiscardableLayout
{
    void Discard();
}

// A layout made for the screen or for print; the engine makes another when the media environment says the other.
internal interface IPrintLayout
{
    bool Printing { get; }

    // Takes over the viewport of the layout it replaces.
    void Resized(double width, double height, double devicePixelRatio);
}
