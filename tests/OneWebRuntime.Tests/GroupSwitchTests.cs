using System;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

[CollectionDefinition("Feature switches", DisableParallelization = true)]
public sealed class FeatureSwitchGroup;

/// <summary>The optional spec groups a published app can leave out: with the feature switch off a realm does not install the group.</summary>
[Collection("Feature switches")]
public sealed class GroupSwitchTests
{
    private const string Svg = "RecursiveAI.OneWebRuntime.Group.Svg";
    private const string Crypto = "RecursiveAI.OneWebRuntime.Group.Crypto";

    private static string Eval(Env env, string source) => env.Page.Engine.ToDisplayString(env.Page.Engine.Evaluate(source));

    private const string Probe = "typeof SVGRectElement + ' ' + typeof SubtleCrypto + ' ' + typeof Node + ' ' + typeof fetch";

    [Fact]
    public void A_group_left_out_is_not_installed_and_the_rest_still_is()
    {
        Assert.Equal("function function function function", Eval(new Env(MutableDocument.Parse("<p></p>")), Probe));

        AppContext.SetSwitch(Svg, false);
        AppContext.SetSwitch(Crypto, false);
        try
        {
            Assert.Equal("undefined undefined function function", Eval(new Env(MutableDocument.Parse("<p></p>")), Probe));
        }
        finally
        {
            AppContext.SetSwitch(Svg, true);
            AppContext.SetSwitch(Crypto, true);
        }

        Assert.Equal("function function function function", Eval(new Env(MutableDocument.Parse("<p></p>")), Probe));
    }
}
