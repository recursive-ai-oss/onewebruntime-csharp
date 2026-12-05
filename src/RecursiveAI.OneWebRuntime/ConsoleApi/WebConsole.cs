using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.ConsoleApi;

/// <summary>
/// The Console Standard's <c>console</c> namespace over an <see cref="IConsoleSink"/>: the logging, counting, timing and grouping
/// methods, with the Formatter (§2.2: <c>%s %d %i %f %o %O %c</c>) and a Printer that joins the arguments with spaces.
/// </summary>
/// <remarks>
/// <para>Arguments are plain objects: C# values (<see cref="string"/>, numbers, <see cref="bool"/>, null) format as their script
/// counterparts, any other object through <see cref="ToText"/> and <see cref="Inspect"/>, which a script host replaces so script values
/// print as script prints them.</para>
/// <para>Deviations: the formatter reads the first argument once from left to right, so text a specifier produced is never scanned for
/// further specifiers (the specification's recursion would rescan it); <c>%c</c> consumes its argument and prints nothing.</para>
/// <para>Event-loop thread only. The clock is the host's monotonic clock, so timers are deterministic under a manual clock.</para>
/// </remarks>
public sealed class WebConsole
{
    private readonly IConsoleSink _sink;
    private readonly IClock _clock;
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _timers = new(StringComparer.Ordinal);
    private int _groupDepth;

    /// <summary>Creates a console.</summary>
    /// <param name="sink">Where messages go.</param>
    /// <param name="clock">The clock <c>console.time</c> reads.</param>
    public WebConsole(IConsoleSink sink, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(clock);
        _sink = sink;
        _clock = clock;
    }

    /// <summary>How <c>%s</c> and plain printing convert a non-string argument; the default handles C# values.</summary>
    public Func<object?, string> ToText { get; set; } = DefaultText;

    /// <summary>How <c>%o</c>, <c>%O</c>, <c>dir</c> and objects among the printed arguments are shown; the default is <see cref="ToText"/>.</summary>
    public Func<object?, string>? InspectValue { get; set; }

    /// <summary>Gives <c>console.trace</c> its stack text; null for none.</summary>
    public Func<string?>? StackProvider { get; set; }

    /// <summary>The open group depth.</summary>
    public int GroupDepth => _groupDepth;

    private string Inspect(object? value) => (InspectValue ?? ToText)(value);

    /// <summary><c>console.assert</c> (§1.1.1): logs an error unless <paramref name="condition"/> holds.</summary>
    /// <param name="condition">The assertion.</param>
    /// <param name="data">Extra values; a first string is appended to "Assertion failed: ".</param>
    public void Assert(bool condition, params object?[] data)
    {
        if (condition)
        {
            return;
        }
        var list = new List<object?>(data ?? []);
        if (list.Count > 0 && list[0] is string first)
        {
            list[0] = "Assertion failed: " + first;
        }
        else
        {
            list.Insert(0, "Assertion failed");
        }
        Logger(ConsoleLevel.Error, list);
    }

    /// <summary><c>console.clear</c> (§1.1.2): empties the group stack and tells the sink.</summary>
    public void Clear()
    {
        _groupDepth = 0;
        _sink.Write(new ConsoleMessage(ConsoleLevel.Clear, "", []));
    }

    /// <summary><c>console.debug</c>.</summary>
    /// <param name="data">The values to print.</param>
    public void Debug(params object?[] data) => Logger(ConsoleLevel.Debug, data);

    /// <summary><c>console.error</c>.</summary>
    /// <param name="data">The values to print.</param>
    public void Error(params object?[] data) => Logger(ConsoleLevel.Error, data);

    /// <summary><c>console.info</c>.</summary>
    /// <param name="data">The values to print.</param>
    public void Info(params object?[] data) => Logger(ConsoleLevel.Info, data);

    /// <summary><c>console.log</c>.</summary>
    /// <param name="data">The values to print.</param>
    public void Log(params object?[] data) => Logger(ConsoleLevel.Log, data);

    /// <summary><c>console.warn</c>.</summary>
    /// <param name="data">The values to print.</param>
    public void Warn(params object?[] data) => Logger(ConsoleLevel.Warn, data);

    /// <summary><c>console.dirxml</c>: printed as <c>log</c> does.</summary>
    /// <param name="data">The values to print.</param>
    public void DirXml(params object?[] data) => Logger(ConsoleLevel.Log, data);

    /// <summary><c>console.dir</c> (§1.1.5): the item in generic object form.</summary>
    /// <param name="item">The value to show.</param>
    public void Dir(object? item) => Emit(ConsoleLevel.Dir, Inspect(item), [item]);

    /// <summary><c>console.trace</c> (§1.1.3): the message and the stack.</summary>
    /// <param name="data">Optional values to print before the stack.</param>
    public void Trace(params object?[] data)
    {
        string text = data is { Length: > 0 } ? "Trace: " + Format(data) : "Trace";
        Emit(ConsoleLevel.Trace, text, data ?? [], StackProvider?.Invoke());
    }

    /// <summary><c>console.count</c> (§1.2.1): "label: n".</summary>
    /// <param name="label">The counter; <c>default</c> when omitted.</param>
    public void Count(string label = "default")
    {
        _counts.TryGetValue(label, out int n);
        _counts[label] = ++n;
        Emit(ConsoleLevel.Timing, label + ": " + n.ToString(CultureInfo.InvariantCulture), [label]);
    }

    /// <summary><c>console.countReset</c> (§1.2.2).</summary>
    /// <param name="label">The counter; <c>default</c> when omitted.</param>
    public void CountReset(string label = "default")
    {
        if (!_counts.ContainsKey(label))
        {
            Emit(ConsoleLevel.Warn, "Count for '" + label + "' does not exist", [label]);
            return;
        }
        _counts[label] = 0;
    }

    /// <summary><c>console.group</c> (§1.3.1).</summary>
    /// <param name="data">The group's label values; "console.group" when none.</param>
    public void Group(params object?[] data) => OpenGroup(data);

    /// <summary><c>console.groupCollapsed</c>: a group a viewer may show collapsed; the message is the same.</summary>
    /// <param name="data">The group's label values; "console.groupCollapsed" when none.</param>
    public void GroupCollapsed(params object?[] data) => OpenGroup(data);

    /// <summary><c>console.groupEnd</c> (§1.3.3): closes the innermost group; nothing when none is open.</summary>
    public void GroupEnd()
    {
        if (_groupDepth == 0)
        {
            return;
        }
        _groupDepth--;
        _sink.Write(new ConsoleMessage(ConsoleLevel.GroupEnd, "", [], GroupDepth: _groupDepth));
    }

    private void OpenGroup(object?[]? data)
    {
        string label = data is { Length: > 0 } ? Format(data) : "console.group";
        _sink.Write(new ConsoleMessage(ConsoleLevel.GroupStart, label, data ?? [], GroupDepth: _groupDepth));
        _groupDepth++;
    }

    /// <summary><c>console.time</c> (§1.4.1): starts a timer.</summary>
    /// <param name="label">The timer; <c>default</c> when omitted.</param>
    public void Time(string label = "default")
    {
        if (_timers.ContainsKey(label))
        {
            Emit(ConsoleLevel.Warn, "Timer '" + label + "' already exists", [label]);
            return;
        }
        _timers[label] = _clock.MonotonicMilliseconds;
    }

    /// <summary><c>console.timeLog</c> (§1.4.2): prints the elapsed time and the extra values.</summary>
    /// <param name="label">The timer; <c>default</c> when omitted.</param>
    /// <param name="data">Extra values printed after the time.</param>
    public void TimeLog(string label = "default", params object?[] data)
    {
        if (!_timers.TryGetValue(label, out double start))
        {
            Emit(ConsoleLevel.Warn, "Timer '" + label + "' does not exist", [label]);
            return;
        }
        string text = label + ": " + Duration(_clock.MonotonicMilliseconds - start);
        if (data is { Length: > 0 })
        {
            text += " " + Format(data);
        }
        Emit(ConsoleLevel.Timing, text, [label]);
    }

    /// <summary><c>console.timeEnd</c> (§1.4.3): prints the elapsed time and removes the timer.</summary>
    /// <param name="label">The timer; <c>default</c> when omitted.</param>
    public void TimeEnd(string label = "default")
    {
        if (!_timers.Remove(label, out double start))
        {
            Emit(ConsoleLevel.Warn, "Timer '" + label + "' does not exist", [label]);
            return;
        }
        Emit(ConsoleLevel.Timing, label + ": " + Duration(_clock.MonotonicMilliseconds - start), [label]);
    }

    /// <summary>
    /// <c>console.table</c> (§1.1.4): a table of rows and columns. Rows come from the caller (a script host reads them from the object),
    /// so a non-tabular value is logged by <see cref="Log"/> instead.
    /// </summary>
    /// <param name="rows">Row label and cells by column name, in display order.</param>
    /// <param name="columns">The column names in display order, without the index column.</param>
    public void Table(IReadOnlyList<KeyValuePair<string, IReadOnlyDictionary<string, string>>> rows, IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(columns);
        Emit(ConsoleLevel.Table, RenderTable(rows, columns), []);
    }

    private static string Duration(double milliseconds) => milliseconds.ToString("0.###", CultureInfo.InvariantCulture) + "ms";

    // ---- Logger and Printer (§2.1, §2.3) ----

    private void Logger(ConsoleLevel level, IReadOnlyList<object?> args)
    {
        if (args is null || args.Count == 0)
        {
            return;
        }
        Emit(level, Format(args), args);
    }

    private void Emit(ConsoleLevel level, string text, IReadOnlyList<object?> args, string? stack = null) =>
        _sink.Write(new ConsoleMessage(level, text, args, Stack: stack, GroupDepth: _groupDepth));

    /// <summary>
    /// The text the Printer produces for <paramref name="args"/>: the Formatter applied to a first string argument that holds specifiers,
    /// then every remaining value after a space.
    /// </summary>
    /// <param name="args">The arguments.</param>
    /// <returns>The formatted line.</returns>
    public string Format(IReadOnlyList<object?> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var sb = new StringBuilder();
        int next = 0;
        if (args.Count > 1 && args[0] is string target)
        {
            next = 1;
            int i = 0;
            while (i < target.Length)
            {
                char c = target[i];
                if (c == '%' && i + 1 < target.Length && next < args.Count && "sdifoOc".Contains(target[i + 1], StringComparison.Ordinal))
                {
                    object? current = args[next++];
                    switch (target[i + 1])
                    {
                        case 's':
                            sb.Append(current is string s ? s : ToText(current));
                            break;
                        case 'd':
                        case 'i':
                            sb.Append(NumberText(ParseInt(ToText(current))));
                            break;
                        case 'f':
                            sb.Append(NumberText(ParseFloat(ToText(current))));
                            break;
                        case 'o':
                        case 'O':
                            sb.Append(Inspect(current));
                            break;
                        default:
                            break; // %c: the CSS argument is consumed and printed as nothing.
                    }
                    i += 2;
                    continue;
                }
                sb.Append(c);
                i++;
            }
        }
        else if (args.Count > 0)
        {
            sb.Append(args[0] is string only ? only : Plain(args[0]));
            next = 1;
        }
        for (; next < args.Count; next++)
        {
            sb.Append(' ');
            sb.Append(args[next] is string str ? str : Plain(args[next]));
        }
        return sb.ToString();
    }

    // Printer: strings as they are, other values as a viewer shows them.
    private string Plain(object? value) => value is null or bool or double or int or long or float or decimal ? ToText(value) : Inspect(value);

    // ---- helpers shared with script hosts ----

    /// <summary>The default <see cref="ToText"/>: C# values as their script counterparts print.</summary>
    /// <param name="value">The value.</param>
    public static string DefaultText(object? value) => value switch
    {
        null => "null",
        string s => s,
        bool b => b ? "true" : "false",
        double d => NumberText(d),
        float f => NumberText(f),
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    /// <summary>Formats a number as ECMAScript's Number-to-String does for ordinary values (no trailing ".0", <c>NaN</c>, <c>Infinity</c>).</summary>
    /// <param name="d">The number.</param>
    public static string NumberText(double d)
    {
        if (double.IsNaN(d))
        {
            return "NaN";
        }
        if (double.IsPositiveInfinity(d))
        {
            return "Infinity";
        }
        if (double.IsNegativeInfinity(d))
        {
            return "-Infinity";
        }
        if (d == 0)
        {
            return "0";
        }
        string r = d.ToString("R", CultureInfo.InvariantCulture);
        return r.Replace("E+", "e+", StringComparison.Ordinal).Replace("E-", "e-", StringComparison.Ordinal);
    }

    /// <summary>ECMAScript <c>parseInt(text, 10)</c>: the integer prefix after leading white space, or NaN.</summary>
    /// <param name="text">The text.</param>
    public static double ParseInt(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int i = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
        {
            i++;
        }
        bool negative = false;
        if (i < text.Length && (text[i] == '+' || text[i] == '-'))
        {
            negative = text[i] == '-';
            i++;
        }
        int start = i;
        double value = 0;
        while (i < text.Length && text[i] is >= '0' and <= '9')
        {
            value = value * 10 + (text[i] - '0');
            i++;
        }
        if (i == start)
        {
            return double.NaN;
        }
        return negative ? -value : value;
    }

    /// <summary>ECMAScript <c>parseFloat(text)</c>: the longest decimal literal prefix after leading white space, or NaN.</summary>
    /// <param name="text">The text.</param>
    public static double ParseFloat(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string t = text.TrimStart();
        int i = 0;
        if (i < t.Length && (t[i] == '+' || t[i] == '-'))
        {
            i++;
        }
        if (string.CompareOrdinal(t, i, "Infinity", 0, 8) == 0)
        {
            return t[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity;
        }
        int digits = 0;
        while (i < t.Length && t[i] is >= '0' and <= '9')
        {
            i++;
            digits++;
        }
        if (i < t.Length && t[i] == '.')
        {
            i++;
            while (i < t.Length && t[i] is >= '0' and <= '9')
            {
                i++;
                digits++;
            }
        }
        if (digits == 0)
        {
            return double.NaN;
        }
        if (i < t.Length && (t[i] == 'e' || t[i] == 'E'))
        {
            int j = i + 1;
            if (j < t.Length && (t[j] == '+' || t[j] == '-'))
            {
                j++;
            }
            int expStart = j;
            while (j < t.Length && t[j] is >= '0' and <= '9')
            {
                j++;
            }
            if (j > expStart)
            {
                i = j;
            }
        }
        return double.TryParse(t.AsSpan(0, i), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
    }

    private static string RenderTable(IReadOnlyList<KeyValuePair<string, IReadOnlyDictionary<string, string>>> rows, IReadOnlyList<string> columns)
    {
        var header = new List<string> { "(index)" };
        header.AddRange(columns);
        var cells = new List<string[]>();
        foreach (var row in rows)
        {
            var line = new string[header.Count];
            line[0] = row.Key;
            for (int c = 0; c < columns.Count; c++)
            {
                line[c + 1] = row.Value.TryGetValue(columns[c], out string? v) ? v : "";
            }
            cells.Add(line);
        }
        int[] width = new int[header.Count];
        for (int c = 0; c < header.Count; c++)
        {
            width[c] = header[c].Length;
            foreach (string[] line in cells)
            {
                width[c] = Math.Max(width[c], line[c].Length);
            }
            width[c] += 2;
        }
        var sb = new StringBuilder();
        Rule(sb, width, '┌', '┬', '┐');
        Row(sb, width, header.ToArray());
        Rule(sb, width, '├', '┼', '┤');
        foreach (string[] line in cells)
        {
            Row(sb, width, line);
        }
        Rule(sb, width, '└', '┴', '┘');
        return sb.ToString().TrimEnd('\n');
    }

    private static void Rule(StringBuilder sb, int[] width, char left, char mid, char right)
    {
        sb.Append(left);
        for (int c = 0; c < width.Length; c++)
        {
            sb.Append('─', width[c]);
            sb.Append(c == width.Length - 1 ? right : mid);
        }
        sb.Append('\n');
    }

    private static void Row(StringBuilder sb, int[] width, string[] cells)
    {
        sb.Append('│');
        for (int c = 0; c < width.Length; c++)
        {
            sb.Append(' ').Append(cells[c]).Append(' ', width[c] - cells[c].Length - 1).Append('│');
        }
        sb.Append('\n');
    }
}
