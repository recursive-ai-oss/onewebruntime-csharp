using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Tests.HtmlBehaviour;

/// <summary>A form submission handler that records what the host was asked to submit.</summary>
internal sealed class RecordingSubmissions : IFormSubmissionHandler
{
    public List<FormSubmission> Submissions { get; } = [];

    public void Submit(FormSubmission submission) => Submissions.Add(submission);
}

internal static class HtmlFixture
{
    public static (Document Document, DomHost Host, RecordingSubmissions Forms) Make(string body, string head = "")
    {
        var forms = new RecordingSubmissions();
        var seams = new WebHost { FormSubmission = forms };
        var host = new DomHost(MutableDocument.Parse("<!doctype html><html><head>" + head + "</head><body>" + body + "</body></html>"), seams);
        host.MakeCurrent();
        return (host.DocumentObject, host, forms);
    }

    public static T Get<T>(this Document d, string id)
        where T : Element => (T)d.GetElementById(id)!;

    public static List<string> Log(this EventTarget target, params string[] types)
    {
        var log = new List<string>();
        foreach (var t in types)
        {
            string type = t;
            target.AddEventListener(type, DomFixture.L(e => log.Add(type + "@" + ((e.Target as Element)?.Id ?? e.Target?.GetType().Name))));
        }
        return log;
    }
}
