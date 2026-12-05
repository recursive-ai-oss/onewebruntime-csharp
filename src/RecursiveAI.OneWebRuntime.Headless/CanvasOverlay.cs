using System;
using System.Collections.Generic;
using OneRender.Image;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Headless;

// Workaround: onerender canvas hook. The renderer paints no canvas content, so after the page is rasterized each canvas bitmap is composited
// into its padding box here. It ignores stacking order, clips and transforms of the canvas's ancestors; delete this file and its two call
// sites in HeadlessPage once the renderer takes canvas bitmaps itself.
/// <summary>Composites canvas bitmaps into a captured page image until the renderer paints canvas content itself. Event-loop thread only.</summary>
public sealed class CanvasOverlay
{
    private readonly Dictionary<HTMLCanvasElement, ICanvasSurface> _surfaces = [];

    /// <summary>Records the latest bitmap of a canvas; wire it to <c>OneImageCanvasHost.CanvasChanged</c>.</summary>
    /// <param name="canvas">The canvas element.</param>
    /// <param name="surface">Its bitmap.</param>
    public void Changed(HTMLCanvasElement canvas, ICanvasSurface surface) => _surfaces[canvas] = surface;

    /// <summary>Draws every connected canvas bitmap into its content box in <paramref name="image"/>.</summary>
    /// <param name="image">A captured page image.</param>
    /// <param name="devicePixelRatio">The capture's device pixel ratio.</param>
    public void Apply(RgbaImage image, double devicePixelRatio)
    {
        foreach ((HTMLCanvasElement canvas, ICanvasSurface surface) in _surfaces)
        {
            if (!canvas.IsConnected || surface.Width == 0 || surface.Height == 0)
            {
                continue;
            }

            var r = canvas.GetBoundingClientRect();
            double left = (r.Left + canvas.ClientLeft) * devicePixelRatio, top = (r.Top + canvas.ClientTop) * devicePixelRatio;
            double width = canvas.ClientWidth * devicePixelRatio, height = canvas.ClientHeight * devicePixelRatio;
            if (!(width > 0) || !(height > 0))
            {
                continue;
            }

            int x0 = Math.Max(0, (int)Math.Round(left)), y0 = Math.Max(0, (int)Math.Round(top));
            int x1 = Math.Min(image.Width, (int)Math.Round(left + width)), y1 = Math.Min(image.Height, (int)Math.Round(top + height));
            if (x1 <= x0 || y1 <= y0)
            {
                continue;
            }

            byte[] src = new byte[surface.Width * surface.Height * 4];
            surface.GetPixels(0, 0, surface.Width, surface.Height, src);
            for (int y = y0; y < y1; y++)
            {
                int sy = Math.Clamp((int)((y + 0.5 - top) / height * surface.Height), 0, surface.Height - 1);
                for (int x = x0; x < x1; x++)
                {
                    int sx = Math.Clamp((int)((x + 0.5 - left) / width * surface.Width), 0, surface.Width - 1);
                    int s = ((sy * surface.Width) + sx) * 4, d = ((y * image.Width) + x) * 4;
                    int a = src[s + 3];
                    if (a == 0)
                    {
                        continue;
                    }

                    for (int k = 0; k < 3; k++)
                    {
                        image.Pixels[d + k] = (byte)(((src[s + k] * a) + (image.Pixels[d + k] * (255 - a)) + 127) / 255);
                    }

                    image.Pixels[d + 3] = (byte)(a + (image.Pixels[d + 3] * (255 - a) + 127) / 255);
                }
            }
        }
    }
}
