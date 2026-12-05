using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.ConsoleApi;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class ConsoleTests
{
    private static (WebConsole Console, RecordingConsole Sink, ManualClock Clock) Make()
    {
        var sink = new RecordingConsole();
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        return (new WebConsole(sink, clock), sink, clock);
    }

    [Fact]
    public void The_formatter_applies_s_d_i_f_o_O_and_c_then_appends_the_rest()
    {
        var (c, sink, _) = Make();
        c.Log("%s is %d years and %i days, %f tall %c%o|%O", "Bob", "42.9", 7.8, "1.75m", "color: red", "obj", "OBJ", "extra", 5.5, true);
        Assert.Equal("Bob is 42 years and 7 days, 1.75 tall obj|OBJ extra 5.5 true", sink.Messages[0].Text);
    }

    [Fact]
    public void Missing_arguments_leave_the_specifier_and_a_non_string_first_argument_is_not_formatted()
    {
        var (c, sink, _) = Make();
        c.Log("%s and %s", "one");
        c.Log(5, "%s", "x");
        c.Log("100%", "done");
        c.Log("%d", "abc");
        c.Log("%i|%f", double.PositiveInfinity, "3.5e2px");
        Assert.Equal("one and %s", sink.Messages[0].Text);
        Assert.Equal("5 %s x", sink.Messages[1].Text);
        Assert.Equal("100% done", sink.Messages[2].Text);
        Assert.Equal("NaN", sink.Messages[3].Text);
        Assert.Equal("NaN|350", sink.Messages[4].Text);
    }

    [Fact]
    public void Levels_map_to_the_sink_and_groups_indent_by_depth()
    {
        var (c, sink, _) = Make();
        c.Info("i");
        c.Warn("w");
        c.Error("e");
        c.Debug("d");
        c.Group("outer", 1);
        c.Log("inside");
        c.GroupCollapsed();
        c.Log("deeper");
        c.GroupEnd();
        c.GroupEnd();
        c.GroupEnd();
        c.Log("out");
        Assert.Equal([ConsoleLevel.Info, ConsoleLevel.Warn, ConsoleLevel.Error, ConsoleLevel.Debug, ConsoleLevel.GroupStart, ConsoleLevel.Log, ConsoleLevel.GroupStart, ConsoleLevel.Log, ConsoleLevel.GroupEnd, ConsoleLevel.GroupEnd, ConsoleLevel.Log],
            System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(sink.Messages, m => m.Level)));
        Assert.Equal("outer 1", sink.Messages[4].Text);
        Assert.Equal("console.group", sink.Messages[6].Text);
        Assert.Equal([0, 0, 0, 0, 0, 1, 1, 2, 1, 0, 0], System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(sink.Messages, m => m.GroupDepth)));
    }

    [Fact]
    public void Assert_count_and_time_follow_the_console_standard()
    {
        var (c, sink, clock) = Make();
        c.Assert(true, "fine");
        c.Assert(false);
        c.Assert(false, "details", 3);
        c.Assert(false, 7);
        c.Count();
        c.Count();
        c.Count("x");
        c.CountReset();
        c.Count();
        c.CountReset("nope");
        c.Time("t");
        clock.Advance(TimeSpan.FromMilliseconds(12.5));
        c.TimeLog("t", "so far");
        clock.Advance(TimeSpan.FromMilliseconds(7.5));
        c.TimeEnd("t");
        c.TimeEnd("t");
        c.Time("u");
        c.Time("u");
        Assert.Equal(
            ["Assertion failed", "Assertion failed: details 3", "Assertion failed 7", "default: 1", "default: 2", "x: 1", "default: 1",
             "Count for 'nope' does not exist", "t: 12.5ms so far", "t: 20ms", "Timer 't' does not exist", "Timer 'u' already exists"],
            System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(sink.Messages, m => m.Text)));
        Assert.Equal(ConsoleLevel.Warn, sink.Messages[7].Level);
    }

    [Fact]
    public void Table_renders_an_index_column_and_the_columns()
    {
        var (c, sink, _) = Make();
        c.Table(
            [
                new("0", new Dictionary<string, string> { ["a"] = "1", ["b"] = "x" }),
                new("1", new Dictionary<string, string> { ["a"] = "22" }),
            ],
            ["a", "b"]);
        Assert.Equal(ConsoleLevel.Table, sink.Messages[0].Level);
        Assert.Equal("┌─────────┬────┬───┐\n│ (index) │ a  │ b │\n├─────────┼────┼───┤\n│ 0       │ 1  │ x │\n│ 1       │ 22 │   │\n└─────────┴────┴───┘", sink.Messages[0].Text);
    }

    [Fact]
    public void Script_console_formats_script_values()
    {
        var env = new Env();
        env.Script("""
            console.log('%s=%d', 'n', 3, {a: 1, b: [1, 2, {c: 'x'}]}, [1, 'two'], undefined, null, function foo() {});
            console.warn('careful'); console.group('g'); console.error(new Error('bad').message); console.groupEnd();
            console.table([{x: 1, y: 'a'}, {x: 2}]);
            console.assert(1 === 2, 'math');
            console.count('k'); console.trace('here');
            """);
        Assert.Equal("n=3 { a: 1, b: [ 1, 2, { c: 'x' } ] } [ 1, 'two' ] undefined null [Function: foo]", env.Console.Messages[0].Text);
        Assert.Equal(ConsoleLevel.Warn, env.Console.Messages[1].Level);
        Assert.Equal(1, env.Console.Messages[3].GroupDepth);
        Assert.Contains("(index)", env.Console.Messages[5].Text, StringComparison.Ordinal);
        Assert.Equal("Assertion failed: math", env.Console.Messages[6].Text);
        Assert.Equal("k: 1", env.Console.Messages[7].Text);
        Assert.Equal(ConsoleLevel.Trace, env.Console.Messages[8].Level);
        Assert.False(string.IsNullOrEmpty(env.Console.Messages[8].Stack));
    }
}
