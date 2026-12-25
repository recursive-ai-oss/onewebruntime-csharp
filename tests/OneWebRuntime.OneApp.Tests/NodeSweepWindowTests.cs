using System;
using Xunit;

namespace RecursiveAI.OneWebRuntime.OneApp.Tests;

public sealed class NodeSweepWindowTests
{
    // OneUI keeps its elements by handle and goes on editing them, also after a script has taken one out.
    [Fact]
    public void A_component_can_still_update_an_element_that_script_removed()
    {
        using var w = TestWindow.Start(new Plain());
        var plain = (Plain)w.Root;
        plain.Text = "first";
        w.Settle();
        w.Eval("document.getElementById('t').remove()");
        for (int i = 0; i < 3; i++)
        {
            for (int k = 0; k < 3; k++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            w.Web.Web.RunScript("setTimeout(() => {}, 0)");
            w.Settle();
        }

        plain.Text = "second";
        w.Settle();
        Assert.Null(w.Web.Web.Document.GetElementById("t"));
    }
}
