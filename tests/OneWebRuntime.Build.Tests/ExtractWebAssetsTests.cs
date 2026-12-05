using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using Microsoft.Build.Framework;
using RecursiveAI.OneWebRuntime.Build.Tasks;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Build.Tests;

public sealed class ExtractWebAssetsTests
{
    private sealed class Engine : IBuildEngine
    {
        public int Errors;

        public bool ContinueOnError => false;

        public int LineNumberOfTaskNode => 0;

        public int ColumnNumberOfTaskNode => 0;

        public string ProjectFileOfTaskNode => "";

        public bool BuildProjectFile(string projectFileName, string[] targetNames, System.Collections.IDictionary globalProperties, System.Collections.IDictionary targetOutputs) => true;

        public void LogCustomEvent(CustomBuildEventArgs e)
        {
        }

        public void LogErrorEvent(BuildErrorEventArgs e) => Errors++;

        public void LogMessageEvent(BuildMessageEventArgs e)
        {
        }

        public void LogWarningEvent(BuildWarningEventArgs e)
        {
        }
    }

    private static string Zip(string dir, params (string Name, string Text)[] entries)
    {
        string path = Path.Combine(dir, "assets.zip");
        using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in entries)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(text);
        }
        return path;
    }

    [Fact]
    public void Unpacks_the_archive_and_writes_the_import_map_script()
    {
        string dir = Directory.CreateTempSubdirectory("owr-extract").FullName;
        try
        {
            string archive = Zip(dir, ("_npm/importmap.json", "{\"imports\":{\"a\":\"/_npm/a/index.js\"}}"), ("_npm/a/index.js", "export const x = 1;"));
            var engine = new Engine();
            var task = new ExtractWebAssets { BuildEngine = engine, ArchivePath = archive, OutputDirectory = Path.Combine(dir, "out") };
            Assert.True(task.Execute());
            Assert.Equal("export const x = 1;", File.ReadAllText(Path.Combine(dir, "out", "_npm", "a", "index.js")));
            string script = File.ReadAllText(Path.Combine(dir, "out", "_npm", "importmap.js"));
            Assert.Contains("type = 'importmap'", script);
            Assert.Contains("JSON.stringify({\"imports\"", script);
            Assert.Contains(task.Files, f => f.GetMetadata("RelativePath") == "_npm/importmap.js");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("../evil.js")]
    [InlineData("/abs.js")]
    [InlineData("a/../../evil.js")]
    [InlineData("a\\b.js")]
    public void Refuses_entries_that_could_leave_the_output_folder(string name)
    {
        string dir = Directory.CreateTempSubdirectory("owr-extract").FullName;
        try
        {
            string archive = Zip(dir, (name, "x"));
            var engine = new Engine();
            var task = new ExtractWebAssets { BuildEngine = engine, ArchivePath = archive, OutputDirectory = Path.Combine(dir, "out") };
            Assert.False(task.Execute());
            Assert.True(engine.Errors > 0);
            Assert.False(File.Exists(Path.Combine(dir, "evil.js")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
