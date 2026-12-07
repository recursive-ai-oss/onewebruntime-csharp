using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Build.Tests;

// The core package's buildTransitive props file sets a runtime default for the apps that reference it: methods with loops are not started at
// the quick JIT tier. A project's own value has to win over it, as it does when NuGet imports the file before the project body.
public sealed class PackageDefaultsTests
{
    private static string PropsFile([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "RecursiveAI.OneWebRuntime", "build", "RecursiveAI.OneWebRuntime.props"));

    private static string Evaluate(string projectBody)
    {
        string dir = Path.Combine(Path.GetTempPath(), "owr-props-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string project = Path.Combine(dir, "consumer.proj");
            File.WriteAllText(project, $"<Project><Import Project=\"{PropsFile()}\" />{projectBody}</Project>");
            var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = dir,
            };
            info.ArgumentList.Add("msbuild");
            info.ArgumentList.Add(project);
            info.ArgumentList.Add("-getProperty:TieredCompilationQuickJitForLoops");
            info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            using Process p = Process.Start(info)!;
            string output = p.StandardOutput.ReadToEnd();
            string error = p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, output + error);
            return output.Trim();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_consuming_project_that_sets_nothing_gets_QuickJitForLoops_off()
    {
        Assert.Equal("false", Evaluate(""));
    }

    [Fact]
    public void An_explicit_true_in_the_project_wins()
    {
        Assert.Equal("true", Evaluate("<PropertyGroup><TieredCompilationQuickJitForLoops>true</TieredCompilationQuickJitForLoops></PropertyGroup>"));
    }
}
