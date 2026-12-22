using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// The layout is told which image each img element shows, including that there is none yet.
public sealed class ImageElementSinkTests
{
    private sealed class Sink : IImageDecoder, IImageElementSink
    {
        public List<string?> Addresses { get; } = [];

        public bool TryDecode(Uri url, ReadOnlyMemory<byte> bytes, out DecodedImage image)
        {
            image = new DecodedImage(1, 1);
            return true;
        }

        public void ImageChanged(MutableNode element, string? address, double density) => Addresses.Add(address);
    }

    [Fact]
    public void An_image_that_is_loading_has_an_empty_address()
    {
        var resolver = new TestResolver().Add("https://app.test/a.png", "x", "image/png");
        var release = resolver.Hold("https://app.test/a.png");
        var sink = new Sink();
        var sync = new ManualSynchronizationContext();
        var host = new WebHost { Resolver = resolver, ImageDecoder = sink, SynchronizationContext = sync };
        var page = new ScriptingContext(host, new Uri("https://app.test/"), MutableDocument.Parse("<body></body>"));
        page.RunClassicScript("const i = document.createElement('img'); i.src = 'a.png'; document.body.append(i);", "test.js");
        sync.RunUntilEmpty();
        Assert.Equal([string.Empty], sink.Addresses);

        release.SetResult();
        Assert.True(System.Threading.SpinWait.SpinUntil(() => { sync.RunUntilEmpty(); return sink.Addresses.Count > 1; }, TimeSpan.FromSeconds(30)));
        Assert.Equal("https://app.test/a.png", sink.Addresses[^1]);
    }
}
