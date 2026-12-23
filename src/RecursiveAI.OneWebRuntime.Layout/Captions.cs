using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Webvtt;

namespace RecursiveAI.OneWebRuntime.Layout;

// The showing WebVTT cues of a video as a transparent document the size of its picture (WebVTT §7, horizontal cues): line, position, size and
// alignment, with b, i, u and ruby. Vertical writing, regions and ::cue style sheets are not drawn.
internal static class Captions
{
    public static string? Document(HTMLVideoElement video, int width, int height)
    {
        var placed = new StringBuilder();
        var stacked = new StringBuilder();
        double font = Math.Max(10, Math.Round(Math.Min(width, height) * 0.05));
        double line = Math.Round(font * 1.3);
        TextTrackList tracks = video.TextTracks;
        for (uint i = 0; i < tracks.Length; i++)
        {
            TextTrack track = tracks[i];
            if (track.Mode != TextTrackMode.Showing || track.Kind is not (TextTrackKind.Subtitles or TextTrackKind.Captions) || track.ActiveCues is not { } cues)
            {
                continue;
            }

            for (uint c = 0; c < cues.Length; c++)
            {
                if (cues[c] is VTTCue cue)
                {
                    Add(cue, line, placed, stacked);
                }
            }
        }

        if (placed.Length == 0 && stacked.Length == 0)
        {
            return null;
        }

        // Cues with no line of their own stack up from the bottom, above where the built-in controls are. The bar has one height whatever the
        // picture's, so on a small picture it takes a larger share.
        double bottom = Math.Round(video.HasAttribute("controls") ? Math.Max(height * 0.22, Math.Min(80, height * 0.4)) : height * 0.04);
        return string.Create(CultureInfo.InvariantCulture, $"<!doctype html><meta charset=utf-8><style>html,body{{margin:0;width:{width}px;height:{height}px;overflow:hidden;background:transparent}}div.c{{font:{font}px/{line}px sans-serif;color:#fff}}span{{background:rgba(0,0,0,.8);padding:0 .2em;box-decoration-break:clone}}</style><body>{placed}<div style=\"position:absolute;left:0;width:100%;bottom:{bottom}px\">{stacked}</div>");
    }

    private static void Add(VTTCue cue, double lineHeight, StringBuilder placed, StringBuilder stacked)
    {
        AlignSetting align = cue.Align;
        bool fromLeft = align is AlignSetting.Start or AlignSetting.Left, fromRight = align is AlignSetting.End or AlignSetting.Right;
        double position = cue.Position.Is1 ? cue.Position.As1() : fromLeft ? 0 : fromRight ? 100 : 50;
        bool lineLeft = cue.PositionAlign == PositionAlignSetting.LineLeft || (cue.PositionAlign == PositionAlignSetting.Auto && fromLeft);
        bool lineRight = cue.PositionAlign == PositionAlignSetting.LineRight || (cue.PositionAlign == PositionAlignSetting.Auto && fromRight);
        double size = Math.Min(cue.Size, lineLeft ? 100 - position : lineRight ? position : Math.Min(position, 100 - position) * 2);
        double left = lineLeft ? position : lineRight ? position - size : position - (size / 2);
        string text = fromLeft ? "left" : fromRight ? "right" : "center";
        string box = string.Create(CultureInfo.InvariantCulture, $"width:{size}%;text-align:{text}");
        if (cue.Line.Is1)
        {
            double at = cue.Line.As1();
            string where = !cue.SnapToLines ? string.Create(CultureInfo.InvariantCulture, $"top:{at}%")
                : at >= 0 ? string.Create(CultureInfo.InvariantCulture, $"top:{at * lineHeight}px")
                : string.Create(CultureInfo.InvariantCulture, $"bottom:{(-at - 1) * lineHeight}px");
            _ = placed.Append(CultureInfo.InvariantCulture, $"<div class=c style=\"position:absolute;left:{left}%;{where};{box}\"><span>");
            Append(placed, cue.Text);
            _ = placed.Append("</span></div>");
        }
        else
        {
            _ = stacked.Append(CultureInfo.InvariantCulture, $"<div class=c style=\"margin-left:{left}%;{box}\"><span>");
            Append(stacked, cue.Text);
            _ = stacked.Append("</span></div>");
        }
    }

    // Cue text to markup: only the formatting tags are kept, without attributes; character references are HTML's own.
    private static void Append(StringBuilder to, string cue)
    {
        for (int i = 0; i < cue.Length; i++)
        {
            char c = cue[i];
            if (c == '<')
            {
                int end = cue.IndexOf('>', i + 1);
                if (end < 0)
                {
                    return;
                }

                ReadOnlySpan<char> tag = cue.AsSpan(i + 1, end - i - 1);
                bool closing = tag.StartsWith("/");
                if (closing)
                {
                    tag = tag[1..];
                }

                int stop = tag.IndexOfAny(" .\t\n");
                string name = (stop < 0 ? tag : tag[..stop]).ToString();
                if (name is "b" or "i" or "u" or "ruby" or "rt")
                {
                    _ = to.Append(closing ? "</" : "<").Append(name).Append('>');
                }

                i = end;
            }
            else
            {
                _ = c switch { '>' => to.Append("&gt;"), '\n' => to.Append("<br>"), _ => to.Append(c) };
            }
        }
    }
}
