using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Hosting;

public sealed partial class ScriptingContext
{
    private readonly HashSet<string> _adoptedFetches = new(StringComparer.Ordinal);

    /// <summary>
    /// Resolves one token of a declarative shadow root's <c>shadowrootadoptedstylesheets</c> (HTML pull request 12339, "adopt declared style
    /// sheets"): the token goes through the import map like any module specifier, and the CSS module it names comes from the module map. A
    /// sheet that is there (or that a synchronous fetch such as a <c>data:</c> URL delivers at once) is adopted as it is, the same object
    /// <c>import()</c> gives; a sheet still being fetched, or one whose fetch failed, leaves an empty stand-in that
    /// <see cref="MutableDocument.CompleteAdoptedSheet"/> replaces when the fetch succeeds.
    /// </summary>
    private AdoptedSheetResolution ResolveAdoptedSheet(string specifier)
    {
        Uri url;
        try
        {
            url = Modules.ResolveModuleSpecifier(specifier, Modules.DocumentUrl);
        }
        catch (Exception e) when (e is ModuleResolutionException or UriFormatException)
        {
            return AdoptedSheetResolution.Unresolvable;
        }

        string id = WebModuleLoader.WithoutFragment(url).AbsoluteUri;
        if (_cssModuleSheets.TryGetValue(id, out Cssom.CSSStyleSheet? known))
        {
            return AdoptedSheetResolution.Ready(known.AsConstructed());
        }

        Task<ModuleScript> fetch = Modules.StartFetch(url, ModuleType.Css, Modules.DocumentUrl, out _, nonce: string.Empty);
        // A sheet already made for the module map is adopted at once, and so is a data: URL, whose body needs no fetch. Anything else finishes
        // in a later task even when the resolver answers at once, as a network fetch always does.
        if (url.Scheme == "data" && fetch.IsCompletedSuccessfully && fetch.Result.Source is { } text)
        {
            return AdoptedSheetResolution.Ready(MakeCssModuleSheet(text, url).AsConstructed());
        }

        if (_adoptedFetches.Add(id))
        {
            Loop.BeginExternal();
            _ = fetch.ContinueWith(
                (task, _) =>
                {
                    try
                    {
                        Loop.QueueTask(TaskSource.Networking, () => CompleteAdoptedFetch(id, url, task));
                    }
                    finally
                    {
                        Loop.EndExternal();
                    }
                },
                null,
                System.Threading.CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return AdoptedSheetResolution.Pending(id);
    }

    private void CompleteAdoptedFetch(string id, Uri url, Task<ModuleScript> task)
    {
        _adoptedFetches.Remove(id);
        // A failed fetch calls nothing: the stand-in stays and stays empty.
        if (Document is { } document && task.IsCompletedSuccessfully && task.Result.Source is { } text)
        {
            document.CompleteAdoptedSheet(id, MakeCssModuleSheet(text, url).AsConstructed());
            Loop.NoteWork();
        }
    }

    /// <summary>
    /// HTML "link type modulepreload" (with the CSS module extension: <c>as=style</c>): fetches the module into the module map so that a later
    /// import, or a declarative adopted style sheet, finds it, then fires <c>load</c> at the link, or <c>error</c> when the fetch failed or
    /// <c>as</c> names no module destination. Only the module itself is fetched, not its static imports.
    /// </summary>
    internal void PreloadModule(RecursiveAI.OneHtml.Mutation.MutableNode link)
    {
        string href = link.GetAttribute("href") ?? string.Empty;
        if (href.Length == 0)
        {
            return;
        }

        string destination = (link.GetAttribute("as") ?? "script").ToLowerInvariant();
        ModuleType? type = destination switch
        {
            "style" => ModuleType.Css,
            "script" or "audioworklet" or "paintworklet" or "serviceworker" or "sharedworker" or "worker" => ModuleType.JavaScript,
            _ => null,
        };
        Uri? url;
        try
        {
            url = Html.UrlResolution.TryResolve(Modules.DocumentUrl, href, DocumentObject?.UrlEncoding, out Uri? resolved) ? resolved : null;
        }
        catch (UriFormatException)
        {
            url = null;
        }

        if (type is null || url is null)
        {
            Loop.QueueTask(TaskSource.Networking, () => FireLinkEvent(link, "error"));
            return;
        }

        string nonce = Html.CspNonce.Of(Dom!, link) ?? string.Empty;
        Task<ModuleScript> fetch = Modules.StartFetch(url, type.Value, Modules.DocumentUrl, out _, nonce);
        Loop.BeginExternal();
        // The preload ends in an event at the element, which may be in no tree and in no script's hands by then.
        Dom.Node held = Dom!.Wrap(link)!;
        _ = fetch.ContinueWith(
            (task, _) =>
            {
                try
                {
                    bool ok = task.IsCompletedSuccessfully && task.Result.Source is not null;
                    Loop.QueueTask(TaskSource.Networking, () =>
                    {
                        // The module is in the module map once the link says so: a CSS module has its sheet, which later imports and adoptions share.
                        if (ok && type == ModuleType.Css)
                        {
                            MakeCssModuleSheet(task.Result.Source!, url);
                        }
                        FireLinkEvent(link, ok ? "load" : "error");
                        GC.KeepAlive(held);
                    });
                }
                finally
                {
                    Loop.EndExternal();
                }
            },
            null,
            System.Threading.CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void FireLinkEvent(RecursiveAI.OneHtml.Mutation.MutableNode link, string type)
    {
        if (!link.IsStale)
        {
            EventDispatcher.Dispatch(new EventTargetRef(link), new DomEvent(type), Document!.EventHooks);
        }
    }
}
