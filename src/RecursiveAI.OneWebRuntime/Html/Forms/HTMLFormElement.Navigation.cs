using RecursiveAI.OneWebRuntime.Encoding;
using System;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Navigation;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

// The end of the form submission algorithm (HTML §4.10.21.3), when the host leaves it to the engine.
public partial class HTMLFormElement
{
    // A form has one planned navigation: submitting again before it starts replaces it.
    private int _plannedSubmission;

    private void Navigate(HTMLElement submitter, string method, string action, string enctype, string target, Fetch.FormData entries, WebEncoding? encoding)
    {
        if (Ctx.Scripting is not { Navigable: { } navigable } scripting
            || UrlParser.Parse(action, UrlParser.Parse(NodeDocument.BaseUrl, null), NodeDocument.UrlEncoding) is not { } url)
        {
            return;
        }

        target = LinkTarget.Of(target);
        LinkTarget.Relation(GetAttribute("rel"), target, out bool noOpener, out bool noReferrer);

        byte[]? body = null;
        string? contentType = null;
        bool http = url.Scheme is "http" or "https";
        if (method == "post" && http)
        {
            if (enctype == "multipart/form-data")
            {
                string boundary = "----formdata-onewebruntime-" + Guid.NewGuid().ToString("N");
                contentType = enctype + "; boundary=" + boundary;
                body = Fetch.Multipart.Serialize(entries, boundary, encoding);
            }
            else if (enctype == "text/plain")
            {
                var text = new StringBuilder();
                foreach (KeyValuePair<string, string> pair in Pairs(entries))
                {
                    text.Append(pair.Key).Append('=').Append(pair.Value).Append("\r\n");
                }

                contentType = enctype;
                body = Encoders.Encode(text.ToString(), encoding);
            }
            else
            {
                contentType = enctype;
                body = System.Text.Encoding.ASCII.GetBytes(FormUrlEncoded.Serialize(Pairs(entries), encoding));
            }
        }
        else if (method == "get" && (http || url.Scheme is "data" or "mailto"))
        {
            // "Mutate action URL": the entries replace the query.
            url.Query = FormUrlEncoded.Serialize(Pairs(entries), encoding);
        }

        Uri? destination = url.Scheme == "about" && url.Serialize().StartsWith("about:blank", StringComparison.Ordinal) ? null : SessionHistory.AsUri(url);
        Navigable? chosen = navigable.ChooseTarget(scripting, target, destination, noOpener, noReferrer, out bool created);
        if (chosen is null || (created && destination is null))
        {
            return;
        }

        // History handling "auto": a form submitted while its document is still loading, or one that asks for the page it is on, replaces.
        bool replace = (!scripting.PageShowing && !(Ctx.Activation?.HasTransient ?? false))
            || (body is null && url.Serialize() == UrlParser.Parse(NodeDocument.URL, null)?.Serialize());
        var request = new NavigationRequest(SessionHistory.AsUri(url), replace && chosen == navigable ? NavigationKind.Replace : NavigationKind.Push)
        {
            Method = body is null ? "GET" : "POST",
            Body = body,
            ContentType = contentType,
            Referrer = noReferrer ? null : scripting.DocumentUrl,
            NoReferrer = noReferrer,
            FormPolicy = scripting.Csp,
            SourceElement = submitter,
            UserInitiated = Ctx.Activation?.HasTransient ?? false,
            FormData = body is null ? null : entries,
        };

        int planned = ++_plannedSubmission;
        scripting.Loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            if (planned != _plannedSubmission)
            {
                return;
            }

            if (chosen == navigable)
            {
                navigable.Navigate(scripting, request);
            }
            else
            {
                chosen.NavigateFrom(scripting, request);
            }
        });
    }

    // The entry list as name-value pairs (§4.10.21.5): a file is its name, and line breaks are CR LF.
    private static List<KeyValuePair<string, string>> Pairs(Fetch.FormData entries)
    {
        var pairs = new List<KeyValuePair<string, string>>();
        foreach (KeyValuePair<string, Union<Files.File, string>> entry in entries.Snapshot())
        {
            pairs.Add(new(Crlf(entry.Key), Crlf(entry.Value.Is1 ? entry.Value.As1().Name : entry.Value.As2())));
        }

        return pairs;
    }
}
