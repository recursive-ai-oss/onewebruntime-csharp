using System;
using System.Collections.Generic;
using System.Globalization;
using RecursiveAI.OneWebRuntime.Webvtt;

namespace RecursiveAI.OneWebRuntime.Media;

// One cue of a WebVTT file, before it becomes a VTTCue.
internal sealed class WebVttCue
{
    public string Id = string.Empty;
    public double Start;
    public double End;
    public string Text = string.Empty;
    public DirectionSetting Vertical = DirectionSetting.Empty;
    public bool SnapToLines = true;
    public double? Line;
    public LineAlignSetting LineAlign = LineAlignSetting.Start;
    public double? Position;
    public PositionAlignSetting PositionAlign = PositionAlignSetting.Auto;
    public double Size = 100;
    public AlignSetting Align = AlignSetting.Center;
}

// The WebVTT file parser (WebVTT §6). It reads untrusted input: it never throws on any text, works in time linear in the input and keeps at
// most MaxCues cues. STYLE and REGION blocks are skipped: nothing draws cues.
internal static class WebVttParser
{
    internal const int MaxCues = 50_000;

    // Null when the text is not a WebVTT file.
    public static List<WebVttCue>? Parse(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        string text = input.Replace('\0', '\uFFFD').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (text.StartsWith('\uFEFF'))
        {
            text = text[1..];
        }

        if (!text.StartsWith("WEBVTT", StringComparison.Ordinal) || (text.Length > 6 && text[6] is not (' ' or '\t' or '\n')))
        {
            return null;
        }

        var cues = new List<WebVttCue>();
        int position = text.IndexOf('\n', StringComparison.Ordinal);
        if (position < 0)
        {
            return cues;
        }

        position++;
        if (position < text.Length && text[position] != '\n')
        {
            // The rest of the header, up to an empty line or a cue.
            Block(text, ref position, inHeader: true);
        }

        while (position < text.Length && cues.Count < MaxCues)
        {
            if (text[position] == '\n')
            {
                position++;
                continue;
            }

            if (Block(text, ref position, inHeader: false) is { } cue)
            {
                cues.Add(cue);
            }
        }

        return cues;
    }

    // "Collect a WebVTT block": the lines up to an empty one; a cue when its first or second line has the arrow.
    private static WebVttCue? Block(string text, ref int position, bool inHeader)
    {
        WebVttCue? cue = null;
        string id = string.Empty;
        int lines = 0;
        bool arrow = false;
        int textStart = -1;
        int textEnd = -1;
        while (position < text.Length)
        {
            int lineStart = position;
            int lineEnd = text.IndexOf('\n', position);
            if (lineEnd < 0)
            {
                lineEnd = text.Length;
            }

            ReadOnlySpan<char> line = text.AsSpan(lineStart, lineEnd - lineStart);
            position = Math.Min(lineEnd + 1, text.Length);
            lines++;
            if (line.Contains("-->", StringComparison.Ordinal))
            {
                if (!inHeader && !arrow && lines <= 2)
                {
                    arrow = true;
                    cue = Timings(line);
                    if (cue is not null)
                    {
                        cue.Id = id;
                    }
                }
                else
                {
                    // The start of the next block.
                    position = lineStart;
                    break;
                }
            }
            else if (line.IsEmpty)
            {
                break;
            }
            else if (arrow)
            {
                if (textStart < 0)
                {
                    textStart = lineStart;
                }

                textEnd = lineEnd;
            }
            else if (lines == 1)
            {
                id = line.ToString();
            }
        }

        if (cue is not null && textStart >= 0)
        {
            cue.Text = text[textStart..textEnd];
        }

        return cue;
    }

    private static WebVttCue? Timings(ReadOnlySpan<char> line)
    {
        int i = 0;
        SkipSpace(line, ref i);
        if (Timestamp(line, ref i) is not { } start)
        {
            return null;
        }

        SkipSpace(line, ref i);
        if (!line[i..].StartsWith("-->", StringComparison.Ordinal))
        {
            return null;
        }

        i += 3;
        SkipSpace(line, ref i);
        if (Timestamp(line, ref i) is not { } end)
        {
            return null;
        }

        var cue = new WebVttCue { Start = start, End = end };
        Settings(line[i..], cue);
        return cue;
    }

    private static void SkipSpace(ReadOnlySpan<char> line, ref int i)
    {
        while (i < line.Length && line[i] is ' ' or '\t' or '\f')
        {
            i++;
        }
    }

    // [hours:]mm:ss.ttt
    private static double? Timestamp(ReadOnlySpan<char> line, ref int i)
    {
        int digits = Digits(line, ref i, out double first);
        if (digits == 0 || i >= line.Length || line[i++] != ':')
        {
            return null;
        }

        bool hours = digits != 2 || first > 59;
        if (Digits(line, ref i, out double second) != 2)
        {
            return null;
        }

        double third;
        if (hours || (i < line.Length && line[i] == ':'))
        {
            if (i >= line.Length || line[i++] != ':' || Digits(line, ref i, out third) != 2)
            {
                return null;
            }
        }
        else
        {
            third = second;
            second = first;
            first = 0;
        }

        if (i >= line.Length || line[i++] != '.' || Digits(line, ref i, out double thousandths) != 3 || second > 59 || third > 59)
        {
            return null;
        }

        double time = (first * 3600) + (second * 60) + third + (thousandths / 1000);
        return double.IsFinite(time) ? time : null;
    }

    private static int Digits(ReadOnlySpan<char> line, ref int i, out double value)
    {
        value = 0;
        int count = 0;
        for (; i < line.Length && char.IsAsciiDigit(line[i]); i++, count++)
        {
            value = (value * 10) + (line[i] - '0');
        }

        return count;
    }

    private static void Settings(ReadOnlySpan<char> settings, WebVttCue cue)
    {
        foreach (string setting in settings.ToString().Split([' ', '\t', '\f'], StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = setting.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || colon == setting.Length - 1)
            {
                continue;
            }

            string value = setting[(colon + 1)..];
            int comma = value.IndexOf(',', StringComparison.Ordinal);
            string head = comma < 0 ? value : value[..comma];
            string? tail = comma < 0 ? null : value[(comma + 1)..];
            switch (setting[..colon])
            {
                case "vertical" when value is "rl" or "lr":
                    cue.Vertical = value == "rl" ? DirectionSetting.Rl : DirectionSetting.Lr;
                    break;
                case "line":
                    Line(head, tail, cue);
                    break;
                case "position" when Percentage(head) is { } at:
                    if (tail is null)
                    {
                        cue.Position = at;
                    }
                    else if (tail is "line-left" or "center" or "line-right")
                    {
                        cue.Position = at;
                        cue.PositionAlign = tail == "line-left" ? PositionAlignSetting.LineLeft
                            : tail == "center" ? PositionAlignSetting.Center : PositionAlignSetting.LineRight;
                    }

                    break;
                case "size" when Percentage(value) is { } size:
                    cue.Size = size;
                    break;
                case "align":
                    cue.Align = value switch
                    {
                        "start" => AlignSetting.Start,
                        "center" => AlignSetting.Center,
                        "end" => AlignSetting.End,
                        "left" => AlignSetting.Left,
                        "right" => AlignSetting.Right,
                        _ => cue.Align,
                    };
                    break;
            }
        }
    }

    private static void Line(string head, string? tail, WebVttCue cue)
    {
        if (tail is not (null or "start" or "center" or "end"))
        {
            return;
        }

        if (Percentage(head) is { } percent)
        {
            cue.Line = percent;
            cue.SnapToLines = false;
        }
        else if (Number(head, sign: true) is { } number)
        {
            cue.Line = number;
            cue.SnapToLines = true;
        }
        else
        {
            return;
        }

        cue.LineAlign = tail == "center" ? LineAlignSetting.Center : tail == "end" ? LineAlignSetting.End : LineAlignSetting.Start;
    }

    private static double? Percentage(string value) =>
        value.EndsWith('%') && Number(value[..^1], sign: false) is { } n && n <= 100 ? n : null;

    // Digits with at most one dot between two of them, and a leading minus sign when allowed.
    private static double? Number(string value, bool sign)
    {
        int first = sign && value.StartsWith('-') ? 1 : 0;
        int dot = -1;
        for (int i = first; i < value.Length; i++)
        {
            if (value[i] == '.' && dot < 0 && i > first && i < value.Length - 1)
            {
                dot = i;
            }
            else if (!char.IsAsciiDigit(value[i]))
            {
                return null;
            }
        }

        return value.Length > first
            && double.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n)
            && double.IsFinite(n) ? n : null;
    }
}
