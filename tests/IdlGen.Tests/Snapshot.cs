using System.IO;
using System.Runtime.CompilerServices;

namespace RecursiveAI.IdlGen.Tests;

/// <summary>Locates the committed Web IDL snapshot.</summary>
internal static class Snapshot
{
    private static string? s_dir;

    public static string Directory => s_dir ??= Find();

    private static string Find([CallerFilePath] string here = "")
    {
        // tests/IdlGen.Tests/Snapshot.cs -> repository root -> idl
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
        return Path.Combine(root, "idl");
    }
}
