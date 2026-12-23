using System;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class ImageChoiceUnchangedTests
{
    [Fact]
    public void An_image_that_had_no_choice_and_still_has_none_is_not_laid_out_again()
    {
        var store = new OneRender.Image.ImageStore(_ => null, "https://app.test/");
        var decoder = new OneRenderImageDecoder(store);
        var factory = new OneRenderLayoutFactory
        {
            Images = store,
            ImageDecoder = decoder,
            Fonts = OneRender.Image.FontProviders.CreateDefault(),
        };
        MutableDocument document = MutableDocument.Parse("<img alt=x><p>text</p>");
        ILayoutProvider provider = factory.Create(document, new Uri("https://app.test/"));
        provider.UpdateStyleAndLayout();
        int generation = factory.Current!.Page.Generation;

        MutableNode image = document.DocumentElement.LastChild.FirstChild;
        Assert.Equal("img", image.LocalName);
        ((IImageElementSink)decoder).ImageChanged(image, null, 1);
        provider.UpdateStyleAndLayout();

        Assert.Equal(generation, factory.Current!.Page.Generation);
    }
}
