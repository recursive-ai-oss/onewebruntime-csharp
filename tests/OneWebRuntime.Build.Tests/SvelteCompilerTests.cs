using System;
using RecursiveAI.OneWebRuntime.Build.Svelte;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Build.Tests;

/// <summary>
/// The Svelte compile step, with the compiler read out of a build's <c>assets.zip</c>. The archive comes from a sample build (it holds the resolved
/// <c>svelte</c> package); set <c>OWR_SVELTE_ARCHIVE</c> to its path to run these.
/// </summary>
public sealed class SvelteCompilerTests
{
    private static SvelteCompiler Open()
    {
        string? archive = Environment.GetEnvironmentVariable("OWR_SVELTE_ARCHIVE");
        Assert.SkipUnless(archive is not null, "set OWR_SVELTE_ARCHIVE to the assets.zip of a build that resolved svelte");
        return SvelteCompiler.Open(archive!);
    }

    [Fact]
    public void A_component_compiles_to_a_module_that_imports_the_runtime_and_the_same_source_gives_the_same_output()
    {
        SvelteCompiler compiler = Open();
        const string source = "<script>let n = $state(0);</script><button onclick={() => n++}>{n}</button>";
        string first = compiler.Compile(source, "js/app/A.svelte", new SvelteCompileOptions()).Code;
        string second = compiler.Compile(source, "js/app/A.svelte", new SvelteCompileOptions()).Code;
        Assert.Contains("svelte/internal/client", first, StringComparison.Ordinal);
        Assert.Equal(first, second);
    }

    [Fact]
    public void A_syntax_error_is_reported_with_the_compilers_code_and_position()
    {
        SvelteCompiler compiler = Open();
        var e = Assert.Throws<SvelteCompileException>(() => compiler.Compile("<div>", "js/app/B.svelte", new SvelteCompileOptions()));
        Assert.False(string.IsNullOrEmpty(e.Code));
        Assert.True(e.Line >= 1);
    }

    [Fact]
    public void The_custom_element_option_registers_the_component_as_an_element()
    {
        SvelteCompiler compiler = Open();
        string code = compiler.Compile("<svelte:options customElement=\"x-demo\" /><p>hi</p>", "js/app/C.svelte", new SvelteCompileOptions { CustomElement = true }).Code;
        Assert.Contains("customElements.define", code, StringComparison.Ordinal);
    }
}
