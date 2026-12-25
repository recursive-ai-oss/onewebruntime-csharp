using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// A document without a browsing context that nothing refers to any more is let go of while the page lives on.
public sealed class DetachedDocumentReleaseTests
{
    [Theory]
    [InlineData("parser")]
    [InlineData("create")]
    [InlineData("clone")]
    [InlineData("response")]
    public void A_document_nothing_refers_to_is_collected(string kind)
    {
        var files = new MapResolver().Add("/index.html", "<body><p>page</p>").Add("/d.html", "<p>response</p>");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        var documents = new List<WeakReference>();
        for (int i = 0; i < 10; i++)
        {
            documents.Add(Make(page, kind));
        }

        page.RunUntilIdle();
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        // The last one may still be on the stack or in a register.
        Assert.InRange(documents.Count(d => d.IsAlive), 0, 1);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Make(HeadlessPage page, string kind)
    {
        using IDisposable current = page.Script.MakeCurrent();
        Document own = page.Script.DocumentObject!;
        if (kind == "response")
        {
            var request = new XMLHttpRequest();
            request.ResponseType = XMLHttpRequestResponseType.Document;
            request.Open("GET", new Uri(Pages.Root, "d.html").AbsoluteUri);
            request.Send(null);
            page.RunUntilIdle();
            return new WeakReference(request.ResponseXML!);
        }

        return new WeakReference(kind switch
        {
            "parser" => new DOMParser().ParseFromString("<p>x</p>", DOMParserSupportedType.TextHtml),
            "create" => own.Implementation.CreateHTMLDocument("x"),
            _ => (Document)own.CloneNode(true),
        });
    }
}
