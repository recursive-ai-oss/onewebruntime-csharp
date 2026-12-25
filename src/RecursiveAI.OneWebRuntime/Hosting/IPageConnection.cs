namespace RecursiveAI.OneWebRuntime.Hosting;

// A connection a script environment holds that brings news: a WebSocket or an event stream.
internal interface IPageConnection
{
    bool IsOpen { get; }

    // The environment goes away: close without firing events at it.
    void Disappear();

    // The document is kept for going back to: give up the connection, and keep the page from hearing of it for now.
    void Suspend();

    // A kept document is shown again, after pageshow.
    void Resume();
}
