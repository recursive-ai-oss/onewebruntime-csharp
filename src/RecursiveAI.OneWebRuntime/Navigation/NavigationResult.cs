using System;

namespace RecursiveAI.OneWebRuntime.Navigation;

/// <summary>How a navigation of a <see cref="Navigable"/> ended.</summary>
public enum NavigationOutcome
{
    /// <summary>The new document was shown and its <c>load</c> event and <c>pageshow</c> have been dispatched.</summary>
    Completed,

    /// <summary>A <c>beforeunload</c> listener asked to stay and the host's prompt agreed, or <see cref="Host.INavigationPolicy"/> answered <see cref="Host.NavigationDecision.Cancel"/>. The document stays.</summary>
    Cancelled,

    /// <summary>The host took over the navigation (<see cref="Host.NavigationDecision.Handled"/>) or its response (<see cref="Host.INavigationPolicy.TakeResponse"/>). The document stays.</summary>
    Handled,

    /// <summary>A navigation that started later took its place before this one finished (HTML §7.4.2: the latest navigation wins).</summary>
    Superseded,

    /// <summary>The request failed (a network error from the resolver, a URL that cannot be loaded). The document stays.</summary>
    Failed,

    /// <summary>The response said there is nothing to show (status 204 or 205), so the document stays (HTML §7.4.2.? "handle a navigation response").</summary>
    NoContent,

    /// <summary>The response is of a type that is not shown in a document (a download, a PDF, a video): the document stays. See the navigation notes for the types that are shown.</summary>
    Unsupported,

    /// <summary>A <c>javascript:</c> URL ran and did not evaluate to a string, so no document was replaced (HTML §7.4.2.? "navigate to a javascript: URL").</summary>
    NoDocument,
}

/// <summary>The end of a navigation.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Url">The URL of the document that is active now (the new one for <see cref="NavigationOutcome.Completed"/>, otherwise the one that stayed).</param>
/// <param name="Status">The HTTP status of the response, or 0 when there was none. A 4xx or 5xx response is shown like any other.</param>
public sealed record NavigationResult(NavigationOutcome Outcome, Uri Url, int Status = 0)
{
    /// <summary>Why the request failed, for <see cref="NavigationOutcome.Failed"/> when the resolver or the body threw.</summary>
    public Exception? Error { get; init; }
}

/// <summary>What changed a document's URL without replacing the document.</summary>
public enum SameDocumentNavigationKind
{
    /// <summary>A navigation to a fragment of the document.</summary>
    Fragment,

    /// <summary><c>history.pushState</c>, <c>history.replaceState</c>, or <c>document.open</c>.</summary>
    HistoryUpdate,

    /// <summary>A traversal between session history entries of the document.</summary>
    Traversal,
}
