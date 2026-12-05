using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneWebRuntime.Build.Js;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Build.Tests;

/// <summary>Folding <c>process.env.NODE_ENV</c> must leave valid code when an operand at the right edge of a rewritten expression is parenthesized.</summary>
public sealed class EnvFoldingTests
{
    [Theory]
    [InlineData("development")]
    [InlineData("production")]
    [InlineData("test")]
    public void Parenthesized_operands_keep_their_parentheses_balanced(string environment)
    {
        const string source = """
            export function f(a, b, c) {
              if (!!(process.env.NODE_ENV !== "production") && (a || b) && c) { return 1; }
              const x = process.env.NODE_ENV === "production" ? (a) : (b);
              const y = process.env.NODE_ENV !== "production" && (a || (b));
              const z = process.env.NODE_ENV === "production" || (a && b);
              return [x, y, z];
            }
            """;
        string folded = EnvFolder.Apply(source, "f.mjs", environment);
        Assert.DoesNotContain("process.env", folded);
        ParseResult r = JsParser.Parse(folded, new ParseOptions { Goal = ParseGoal.Module, FileName = "f.mjs" });
        Assert.False(r.HasErrors, folded);
    }
}
