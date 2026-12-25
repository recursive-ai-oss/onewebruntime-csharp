using Xunit;
using Rig = RecursiveAI.OneWebRuntime.Tests.TargetNavigationTests.Rig;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>The legacy <c>which</c> of script-made events that are not key events, or have no button (the values are Chrome's).</summary>
public sealed class LegacyWhichTests
{
    [Theory]
    [InlineData("new UIEvent('x', { which: 7 })", "0")]
    [InlineData("new PointerEvent('pointermove', { button: 1, which: 3 })", "2")]
    [InlineData("new MouseEvent('click', { button: -1 })", "0")]
    public void Which_is_computed_and_the_dictionary_member_is_not_used(string script, string expected)
    {
        Rig r = new Rig().Start("<p></p>");
        Assert.Equal(expected, r.Eval("String(" + script + ".which)"));
    }
}
