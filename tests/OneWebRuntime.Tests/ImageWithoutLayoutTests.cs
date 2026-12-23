using System;
using System.Diagnostics;
using System.Linq;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Layout;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// An image starts to load without a layout being made for it: a layout made while the document is parsed waits for the style sheets.
public sealed class ImageWithoutLayoutTests
{
    private sealed class Decoder : IImageDecoder
    {
        public bool TryDecode(Uri url, ReadOnlyMemory<byte> bytes, out DecodedImage image)
        {
            image = default;
            return false;
        }
    }

    private sealed class Counted(OneRenderLayoutFactory factory) : ILayoutProviderFactory
    {
        public int Made { get; private set; }

        public ILayoutProvider Create(MutableDocument document, Uri documentUrl)
        {
            Made++;
            return factory.Create(document, documentUrl);
        }

        public bool TrySyncMedia(MutableDocument document) => factory.TrySyncMedia(document);
    }

    private readonly ManualSynchronizationContext _sync = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly TestResolver _resolver = new();
    private readonly MediaEnvironment _media = new();
    private readonly Counted _layout;

    public ImageWithoutLayoutTests() =>
        _layout = new Counted(new OneRenderLayoutFactory
        {
            ViewportWidth = 640,
            DevicePixelRatio = 2,
            Fonts = OneRender.Image.FontProviders.CreateDefault(),
            Media = _media,
        });

    private ScriptingContext Load(string html)
    {
        var host = new WebHost
        {
            Clock = _clock,
            Scheduler = _clock,
            SynchronizationContext = _sync,
            Resolver = _resolver,
            Layout = _layout,
            Media = _media,
            ImageDecoder = new Decoder(),
        };
        _resolver.Add("https://app.test/", html, "text/html");
        Navigable navigable = Navigable.Create(host);
        var clock = Stopwatch.StartNew();
        var navigation = navigable.NavigateAsync(new Uri("https://app.test/"));
        while (!navigation.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            _sync.RunUntilEmpty();
        }
        return navigable.ActiveContext;
    }

    private void PumpUntil(Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            _sync.RunUntilEmpty();
            _clock.Advance(TimeSpan.FromMilliseconds(16));
            _clock.RunFrame();
        }
        Assert.True(done());
    }

    [Fact]
    public void The_source_is_chosen_for_the_viewport_without_a_layout()
    {
        Load("<img src=a.png><img srcset='b.png 1x, c.png 2x'>");

        PumpUntil(() => _resolver.Requests.Any(r => r.EndsWith("c.png", StringComparison.Ordinal)));
        Assert.Equal((640, 2d), ((int)_media.Features.Width, _media.Features.DevicePixelRatio));
        Assert.Equal(0, _layout.Made);
    }

    [Fact]
    public void A_lazy_image_waits_for_the_style_sheets_before_a_layout_is_made()
    {
        var sheet = _resolver.Hold("https://app.test/s.css");
        _resolver.Add("https://app.test/s.css", "", "text/css");
        Load("<link rel=stylesheet href=s.css><img src=a.png loading=lazy>");

        for (int i = 0; i < 20; i++)
        {
            _sync.RunUntilEmpty();
            _clock.Advance(TimeSpan.FromMilliseconds(16));
            _clock.RunFrame();
        }
        Assert.Equal(0, _layout.Made);

        sheet.SetResult();
        PumpUntil(() => _resolver.Requests.Any(r => r.EndsWith("a.png", StringComparison.Ordinal)));
        Assert.Equal(1, _layout.Made);
    }
}
