using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace RecursiveAI.OneWebRuntime.Build.Tasks;

/// <summary>
/// The MSBuild face of the npm build step. It reads <c>JsPackage</c> items (the item name is the package, <c>Version</c> metadata the range),
/// an optional <c>package.json</c> and the lock file, and writes the embedded archive, the import map and the extracted declaration files.
/// </summary>
public sealed class ResolveJsPackages : Microsoft.Build.Utilities.Task, ICancelableTask
{
    private volatile Action? _cancel;

    /// <summary>The <c>JsPackage</c> items.</summary>
    public ITaskItem[] Packages { get; set; } = [];

    /// <summary>Path of an existing <c>package.json</c>, or empty.</summary>
    public string PackageJson { get; set; } = "";

    /// <summary>Path of the lock file, or empty to keep the lock in memory.</summary>
    public string LockFile { get; set; } = "";

    /// <summary>Directory for the outputs.</summary>
    [Required]
    public string OutputDirectory { get; set; } = "";

    /// <summary>Directory of the shared metadata and tarball cache; empty selects the default per-user location.</summary>
    public string CacheDirectory { get; set; } = "";

    /// <summary>The registry URL, or empty for the public registry.</summary>
    public string Registry { get; set; } = "";

    /// <summary>Work only from the lock file and the cache.</summary>
    public bool Offline { get; set; }

    /// <summary>Fail instead of rewriting a lock file that does not cover the request.</summary>
    public bool LockedMode { get; set; }

    /// <summary><c>development</c> or <c>production</c>.</summary>
    public string Environment { get; set; } = "development";

    /// <summary>The URL path the packages are served under.</summary>
    public string BaseUrlPath { get; set; } = "";

    /// <summary>The written archive.</summary>
    [Output]
    public string ArchivePath { get; set; } = "";

    /// <summary>The written import map.</summary>
    [Output]
    public string ImportMapPath { get; set; } = "";

    /// <summary>The written package index.</summary>
    [Output]
    public string PackageIndexPath { get; set; } = "";

    /// <inheritdoc />
    public void Cancel() => _cancel?.Invoke();

    /// <inheritdoc />
    public override bool Execute()
    {
        using var cts = new CancellationTokenSource();
        _cancel = cts.Cancel;
        var options = new NpmBuildOptions
        {
            OutputDirectory = OutputDirectory,
            CacheDirectory = string.IsNullOrEmpty(CacheDirectory) ? DefaultCache() : CacheDirectory,
            PackageJsonPath = string.IsNullOrEmpty(PackageJson) ? null : PackageJson,
            LockFilePath = string.IsNullOrEmpty(LockFile) ? null : LockFile,
            Offline = Offline,
            LockedMode = LockedMode,
            Environment = Environment,
        };
        if (!string.IsNullOrEmpty(Registry))
        {
            options.Registry = Registry;
        }

        if (!string.IsNullOrEmpty(BaseUrlPath))
        {
            options.BaseUrlPath = BaseUrlPath;
        }

        foreach (ITaskItem item in Packages)
        {
            string version = item.GetMetadata("Version");
            string entry = item.GetMetadata("Entry");
            string assets = item.GetMetadata("Assets");
            options.Packages.Add(new JsPackageRequest(item.ItemSpec, version, string.IsNullOrWhiteSpace(entry) ? null : entry.Trim(), string.IsNullOrWhiteSpace(assets) ? null : assets));
        }

        try
        {
            NpmBuildResult result = NpmBuild.RunAsync(options, cts.Token).GetAwaiter().GetResult();
            foreach (BuildDiagnostic d in result.Diagnostics)
            {
                Report(d);
            }

            ArchivePath = result.ArchivePath ?? "";
            ImportMapPath = result.ImportMapPath ?? "";
            PackageIndexPath = result.PackageIndexPath ?? "";
            return !Log.HasLoggedErrors;
        }
        catch (NpmBuildException e)
        {
            Log.LogError(null, e.Code, null, LockFile, 0, 0, 0, 0, e.Message);
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private void Report(BuildDiagnostic d)
    {
        switch (d.Severity)
        {
            case BuildSeverity.Error:
                Log.LogError(null, d.Code, null, d.File, d.Line, 0, 0, 0, d.Message);
                break;
            case BuildSeverity.Warning:
                Log.LogWarning(null, d.Code, null, d.File, d.Line, 0, 0, 0, d.Message);
                break;
            default:
                Log.LogMessage(MessageImportance.Normal, d.ToString());
                break;
        }
    }

    private static string DefaultCache()
    {
        string? fromEnv = System.Environment.GetEnvironmentVariable("ONEWEBRUNTIME_NPM_CACHE");
        if (!string.IsNullOrEmpty(fromEnv))
        {
            return fromEnv;
        }

        string baseDir = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(baseDir))
        {
            baseDir = System.IO.Path.GetTempPath();
        }

        return System.IO.Path.Combine(baseDir, "OneWebRuntime", "npm-cache");
    }
}
