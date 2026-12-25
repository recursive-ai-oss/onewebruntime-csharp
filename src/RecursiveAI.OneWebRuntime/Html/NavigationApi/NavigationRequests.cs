using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

public partial class Navigation
{
    // The navigate event of a navigation that loads another document, fired before anything else happens to it (HTML "navigate" and "reload").
    // A navigation without the event's conditions proceeds; the request takes the navigation API state its new entry is to have.
    internal NavigateDecision FireRequest(ScriptingContext initiator, ref NavigationRequest request)
    {
        bool reload = request.Kind == NavigationKind.Reload;
        bool same = OriginAccess.SameOrigin(initiator, Doc);
        if (!reload && (!same || Doc.Navigable?.ShowsInitialBlank(Doc) == true || request.Url.Scheme is not ("http" or "https" or "data" or "blob" or "about" or "file")))
        {
            return NavigateDecision.Proceed;
        }

        UrlRecord? url = reload ? Doc.SessionHistory.Url : UrlParser.Parse(request.Url.AbsoluteUri, null);
        if (url is null)
        {
            return NavigateDecision.Proceed;
        }

        SerializedValue? state = _calling?.State ?? (reload ? CurrentEntry?.Entry.NavigationState : null);
        NavigationType type = request.Kind switch
        {
            NavigationKind.Reload => NavigationType.Reload,
            NavigationKind.Replace => NavigationType.Replace,
            _ => NavigationType.Push,
        };
        NavigateDecision decision = FireNavigate(new NavigateInfo(type, url)
        {
            State = state,
            UserInitiated = request.UserInitiated,
            SourceElement = same ? request.SourceElement : null,
            FormData = type == NavigationType.Reload ? null : request.FormData,
            DownloadRequest = request.Download,
        });
        request = request with { NavigationState = state };
        return decision;
    }
}
