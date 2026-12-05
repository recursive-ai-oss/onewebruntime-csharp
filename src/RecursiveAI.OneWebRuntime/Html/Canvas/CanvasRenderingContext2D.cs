using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The 2D context of a <c>canvas</c> element (HTML §4.12.5.1): every member forwards to the shared <see cref="Canvas2DEngine"/>.</summary>
public partial class CanvasRenderingContext2D
{
    private Canvas2DEngine _e = null!;
    private HTMLCanvasElement _canvas = null!;

    internal static CanvasRenderingContext2D Create(HTMLCanvasElement canvas, Canvas2DEngine engine) => new() { _canvas = canvas, _e = engine };

    /// <summary>Implements <c>canvas</c>.</summary>
    public virtual partial HTMLCanvasElement Canvas => _canvas;

    /// <summary>Implements <c>globalAlpha</c>.</summary>
    public virtual partial double GlobalAlpha { get => _e.GlobalAlpha; set => _e.GlobalAlpha = value; }

    /// <summary>Implements <c>globalCompositeOperation</c>.</summary>
    public virtual partial string GlobalCompositeOperation { get => _e.GlobalCompositeOperation; set => _e.GlobalCompositeOperation = value; }

    /// <summary>Implements <c>imageSmoothingEnabled</c>.</summary>
    public virtual partial bool ImageSmoothingEnabled { get => _e.ImageSmoothingEnabled; set => _e.ImageSmoothingEnabled = value; }

    /// <summary>Implements <c>imageSmoothingQuality</c>.</summary>
    public virtual partial ImageSmoothingQuality ImageSmoothingQuality { get => _e.ImageSmoothingQuality; set => _e.ImageSmoothingQuality = value; }

    /// <summary>Implements <c>strokeStyle</c>.</summary>
    public virtual partial RecursiveAI.OneWebRuntime.Union<string, CanvasGradient, CanvasPattern> StrokeStyle { get => _e.StrokeStyle; set => _e.StrokeStyle = value; }

    /// <summary>Implements <c>fillStyle</c>.</summary>
    public virtual partial RecursiveAI.OneWebRuntime.Union<string, CanvasGradient, CanvasPattern> FillStyle { get => _e.FillStyle; set => _e.FillStyle = value; }

    /// <summary>Implements <c>shadowOffsetX</c>.</summary>
    public virtual partial double ShadowOffsetX { get => _e.ShadowOffsetX; set => _e.ShadowOffsetX = value; }

    /// <summary>Implements <c>shadowOffsetY</c>.</summary>
    public virtual partial double ShadowOffsetY { get => _e.ShadowOffsetY; set => _e.ShadowOffsetY = value; }

    /// <summary>Implements <c>shadowBlur</c>.</summary>
    public virtual partial double ShadowBlur { get => _e.ShadowBlur; set => _e.ShadowBlur = value; }

    /// <summary>Implements <c>shadowColor</c>.</summary>
    public virtual partial string ShadowColor { get => _e.ShadowColor; set => _e.ShadowColor = value; }

    /// <summary>Implements <c>filter</c>.</summary>
    public virtual partial string Filter { get => _e.Filter; set => _e.Filter = value; }

    /// <summary>Implements <c>lineWidth</c>.</summary>
    public virtual partial double LineWidth { get => _e.LineWidth; set => _e.LineWidth = value; }

    /// <summary>Implements <c>lineCap</c>.</summary>
    public virtual partial CanvasLineCap LineCap { get => _e.LineCap; set => _e.LineCap = value; }

    /// <summary>Implements <c>lineJoin</c>.</summary>
    public virtual partial CanvasLineJoin LineJoin { get => _e.LineJoin; set => _e.LineJoin = value; }

    /// <summary>Implements <c>miterLimit</c>.</summary>
    public virtual partial double MiterLimit { get => _e.MiterLimit; set => _e.MiterLimit = value; }

    /// <summary>Implements <c>lineDashOffset</c>.</summary>
    public virtual partial double LineDashOffset { get => _e.LineDashOffset; set => _e.LineDashOffset = value; }

    /// <summary>Implements <c>lang</c>.</summary>
    public virtual partial string Lang { get => _e.Lang; set => _e.Lang = value; }

    /// <summary>Implements <c>font</c>.</summary>
    public virtual partial string Font { get => _e.Font; set => _e.Font = value; }

    /// <summary>Implements <c>textAlign</c>.</summary>
    public virtual partial CanvasTextAlign TextAlign { get => _e.TextAlign; set => _e.TextAlign = value; }

    /// <summary>Implements <c>textBaseline</c>.</summary>
    public virtual partial CanvasTextBaseline TextBaseline { get => _e.TextBaseline; set => _e.TextBaseline = value; }

    /// <summary>Implements <c>direction</c>.</summary>
    public virtual partial CanvasDirection Direction { get => _e.Direction; set => _e.Direction = value; }

    /// <summary>Implements <c>letterSpacing</c>.</summary>
    public virtual partial string LetterSpacing { get => _e.LetterSpacing; set => _e.LetterSpacing = value; }

    /// <summary>Implements <c>fontKerning</c>.</summary>
    public virtual partial CanvasFontKerning FontKerning { get => _e.FontKerning; set => _e.FontKerning = value; }

    /// <summary>Implements <c>fontStretch</c>.</summary>
    public virtual partial CanvasFontStretch FontStretch { get => _e.FontStretch; set => _e.FontStretch = value; }

    /// <summary>Implements <c>fontVariantCaps</c>.</summary>
    public virtual partial CanvasFontVariantCaps FontVariantCaps { get => _e.FontVariantCaps; set => _e.FontVariantCaps = value; }

    /// <summary>Implements <c>textRendering</c>.</summary>
    public virtual partial CanvasTextRendering TextRendering { get => _e.TextRendering; set => _e.TextRendering = value; }

    /// <summary>Implements <c>wordSpacing</c>.</summary>
    public virtual partial string WordSpacing { get => _e.WordSpacing; set => _e.WordSpacing = value; }

    /// <summary>Implements <c>getContextAttributes</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial CanvasRenderingContext2DSettings GetContextAttributes() => _e.GetContextAttributes();

    /// <summary>Implements <c>save</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Save() => _e.Save();

    /// <summary>Implements <c>restore</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Restore() => _e.Restore();

    /// <summary>Implements <c>reset</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Reset() => _e.Reset();

    /// <summary>Implements <c>isContextLost</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial bool IsContextLost() => Canvas2DEngine.IsContextLost();

    /// <summary>Implements <c>scale</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Scale(double x, double y) => _e.Scale(x, y);

    /// <summary>Implements <c>rotate</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Rotate(double angle) => _e.Rotate(angle);

    /// <summary>Implements <c>translate</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Translate(double x, double y) => _e.Translate(x, y);

    /// <summary>Implements <c>transform</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Transform(double a, double b, double c, double d, double e, double f) => _e.Transform(a, b, c, d, e, f);

    /// <summary>Implements <c>getTransform</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial global::RecursiveAI.OneWebRuntime.Geometry.DOMMatrix GetTransform() => _e.GetTransform();

    /// <summary>Implements <c>setTransform</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void SetTransform(double a, double b, double c, double d, double e, double f) => _e.SetTransform(a, b, c, d, e, f);

    /// <summary>Implements <c>setTransform</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void SetTransform(global::RecursiveAI.OneWebRuntime.Geometry.DOMMatrix2DInit? transform) => _e.SetTransform(transform);

    /// <summary>Implements <c>resetTransform</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void ResetTransform() => _e.ResetTransform();

    /// <summary>Implements <c>createLinearGradient</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial CanvasGradient CreateLinearGradient(double x0, double y0, double x1, double y1) => Canvas2DEngine.CreateLinearGradient(x0, y0, x1, y1);

    /// <summary>Implements <c>createRadialGradient</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial CanvasGradient CreateRadialGradient(double x0, double y0, double r0, double x1, double y1, double r1) => Canvas2DEngine.CreateRadialGradient(x0, y0, r0, x1, y1, r1);

    /// <summary>Implements <c>createConicGradient</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial CanvasGradient CreateConicGradient(double startAngle, double x, double y) => Canvas2DEngine.CreateConicGradient(startAngle, x, y);

    /// <summary>Implements <c>createPattern</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial CanvasPattern? CreatePattern(RecursiveAI.OneWebRuntime.Union<HTMLImageElement, global::RecursiveAI.OneWebRuntime.Svg.SVGImageElement, HTMLVideoElement, HTMLCanvasElement, ImageBitmap, OffscreenCanvas> image, string repetition) => _e.CreatePattern(image, repetition);

    /// <summary>Implements <c>clearRect</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void ClearRect(double x, double y, double w, double h) => _e.ClearRect(x, y, w, h);

    /// <summary>Implements <c>fillRect</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void FillRect(double x, double y, double w, double h) => _e.FillRect(x, y, w, h);

    /// <summary>Implements <c>strokeRect</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void StrokeRect(double x, double y, double w, double h) => _e.StrokeRect(x, y, w, h);

    /// <summary>Implements <c>beginPath</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void BeginPath() => _e.BeginPath();

    /// <summary>Implements <c>fill</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Fill(CanvasFillRule fillRule) => _e.Fill(fillRule);

    /// <summary>Implements <c>fill</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Fill(Path2D path, CanvasFillRule fillRule) => _e.Fill(path, fillRule);

    /// <summary>Implements <c>stroke</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Stroke() => _e.Stroke();

    /// <summary>Implements <c>stroke</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Stroke(Path2D path) => _e.Stroke(path);

    /// <summary>Implements <c>clip</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Clip(CanvasFillRule fillRule) => _e.Clip(fillRule);

    /// <summary>Implements <c>clip</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Clip(Path2D path, CanvasFillRule fillRule) => _e.Clip(path, fillRule);

    /// <summary>Implements <c>isPointInPath</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial bool IsPointInPath(double x, double y, CanvasFillRule fillRule) => _e.IsPointInPath(x, y, fillRule);

    /// <summary>Implements <c>isPointInPath</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial bool IsPointInPath(Path2D path, double x, double y, CanvasFillRule fillRule) => Canvas2DEngine.IsPointInPath(path, x, y, fillRule);

    /// <summary>Implements <c>isPointInStroke</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial bool IsPointInStroke(double x, double y) => _e.IsPointInStroke(x, y);

    /// <summary>Implements <c>isPointInStroke</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial bool IsPointInStroke(Path2D path, double x, double y) => _e.IsPointInStroke(path, x, y);

    /// <summary>Implements <c>drawFocusIfNeeded</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void DrawFocusIfNeeded(global::RecursiveAI.OneWebRuntime.Dom.Element element) => Canvas2DEngine.DrawFocusIfNeeded(element);

    /// <summary>Implements <c>drawFocusIfNeeded</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void DrawFocusIfNeeded(Path2D path, global::RecursiveAI.OneWebRuntime.Dom.Element element) => Canvas2DEngine.DrawFocusIfNeeded(path, element);

    /// <summary>Implements <c>fillText</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void FillText(string text, double x, double y, double? maxWidth) => _e.FillText(text, x, y, maxWidth);

    /// <summary>Implements <c>strokeText</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void StrokeText(string text, double x, double y, double? maxWidth) => _e.StrokeText(text, x, y, maxWidth);

    /// <summary>Implements <c>measureText</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial TextMetrics MeasureText(string text) => _e.MeasureText(text);

    /// <summary>Implements <c>drawImage</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void DrawImage(RecursiveAI.OneWebRuntime.Union<HTMLImageElement, global::RecursiveAI.OneWebRuntime.Svg.SVGImageElement, HTMLVideoElement, HTMLCanvasElement, ImageBitmap, OffscreenCanvas> image, double dx, double dy) => _e.DrawImage(image, dx, dy);

    /// <summary>Implements <c>drawImage</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void DrawImage(RecursiveAI.OneWebRuntime.Union<HTMLImageElement, global::RecursiveAI.OneWebRuntime.Svg.SVGImageElement, HTMLVideoElement, HTMLCanvasElement, ImageBitmap, OffscreenCanvas> image, double dx, double dy, double dw, double dh) => _e.DrawImage(image, dx, dy, dw, dh);

    /// <summary>Implements <c>drawImage</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void DrawImage(RecursiveAI.OneWebRuntime.Union<HTMLImageElement, global::RecursiveAI.OneWebRuntime.Svg.SVGImageElement, HTMLVideoElement, HTMLCanvasElement, ImageBitmap, OffscreenCanvas> image, double sx, double sy, double sw, double sh, double dx, double dy, double dw, double dh) => _e.DrawImage(image, sx, sy, sw, sh, dx, dy, dw, dh);

    /// <summary>Implements <c>createImageData</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial ImageData CreateImageData(int sw, int sh, ImageDataSettings? settings) => _e.CreateImageData(sw, sh, settings);

    /// <summary>Implements <c>createImageData</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial ImageData CreateImageData(ImageData imageData) => _e.CreateImageData(imageData);

    /// <summary>Implements <c>getImageData</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial ImageData GetImageData(int sx, int sy, int sw, int sh, ImageDataSettings? settings) => _e.GetImageData(sx, sy, sw, sh, settings);

    /// <summary>Implements <c>putImageData</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void PutImageData(ImageData imageData, int dx, int dy) => _e.PutImageData(imageData, dx, dy);

    /// <summary>Implements <c>putImageData</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void PutImageData(ImageData imageData, int dx, int dy, int dirtyX, int dirtyY, int dirtyWidth, int dirtyHeight) => _e.PutImageData(imageData, dx, dy, dirtyX, dirtyY, dirtyWidth, dirtyHeight);

    /// <summary>Implements <c>setLineDash</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void SetLineDash(System.Collections.Generic.IReadOnlyList<double> segments) => _e.SetLineDash(segments);

    /// <summary>Implements <c>getLineDash</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial System.Collections.Generic.IReadOnlyList<double> GetLineDash() => _e.GetLineDash();

    /// <summary>Implements <c>closePath</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void ClosePath() => _e.ClosePath();

    /// <summary>Implements <c>moveTo</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void MoveTo(double x, double y) => _e.MoveTo(x, y);

    /// <summary>Implements <c>lineTo</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void LineTo(double x, double y) => _e.LineTo(x, y);

    /// <summary>Implements <c>quadraticCurveTo</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void QuadraticCurveTo(double cpx, double cpy, double x, double y) => _e.QuadraticCurveTo(cpx, cpy, x, y);

    /// <summary>Implements <c>bezierCurveTo</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void BezierCurveTo(double cp1x, double cp1y, double cp2x, double cp2y, double x, double y) => _e.BezierCurveTo(cp1x, cp1y, cp2x, cp2y, x, y);

    /// <summary>Implements <c>arcTo</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void ArcTo(double x1, double y1, double x2, double y2, double radius) => _e.ArcTo(x1, y1, x2, y2, radius);

    /// <summary>Implements <c>rect</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Rect(double x, double y, double w, double h) => _e.Rect(x, y, w, h);

    /// <summary>Implements <c>roundRect</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void RoundRect(double x, double y, double w, double h, RecursiveAI.OneWebRuntime.Union<double, global::RecursiveAI.OneWebRuntime.Geometry.DOMPointInit, System.Collections.Generic.IReadOnlyList<RecursiveAI.OneWebRuntime.Union<double, global::RecursiveAI.OneWebRuntime.Geometry.DOMPointInit>>> radii) => _e.RoundRect(x, y, w, h, radii);

    /// <summary>Implements <c>arc</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Arc(double x, double y, double radius, double startAngle, double endAngle, bool counterclockwise) => _e.Arc(x, y, radius, startAngle, endAngle, counterclockwise);

    /// <summary>Implements <c>ellipse</c> (see <see cref="Canvas2DEngine"/>).</summary>
    public virtual partial void Ellipse(double x, double y, double radiusX, double radiusY, double rotation, double startAngle, double endAngle, bool counterclockwise) => _e.Ellipse(x, y, radiusX, radiusY, rotation, startAngle, endAngle, counterclockwise);
}
