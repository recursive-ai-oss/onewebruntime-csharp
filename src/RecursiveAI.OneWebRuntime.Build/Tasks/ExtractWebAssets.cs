using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace RecursiveAI.OneWebRuntime.Build.Tasks;

/// <summary>
/// Unpacks the archive the npm step wrote (<c>assets.zip</c>) into a folder so a web app can serve it as static files, and writes
/// <c>importmap.js</c> beside the import map: a classic script that inserts the map into the page, which a static page can load before its first
/// module script (an import map cannot be loaded from a file, only written into the page).
/// </summary>
public sealed class ExtractWebAssets : Microsoft.Build.Utilities.Task
{
    private const int MaxEntries = 200_000;
    private const long MaxTotalBytes = 1L << 30;

    /// <summary>The archive.</summary>
    [Required]
    public string ArchivePath { get; set; } = "";

    /// <summary>The folder to unpack into; the entries keep their paths under it (<c>_npm/...</c>).</summary>
    [Required]
    public string OutputDirectory { get; set; } = "";

    /// <summary>
    /// True when the app's <c>JsPackageBasePath</c> is relative: <c>importmap.js</c> then resolves the map's URLs against the document's base URL when it
    /// runs, so the app works under any path it is served from. False keeps the absolute URLs the build wrote.
    /// </summary>
    public bool RelativeBase { get; set; }

    /// <summary>The files written, each with <c>RelativePath</c> metadata (forward slashes, relative to the output folder).</summary>
    [Output]
    public ITaskItem[] Files { get; set; } = [];

    /// <inheritdoc />
    public override bool Execute()
    {
        string root = Path.GetFullPath(OutputDirectory);
        if (!root.EndsWith(Path.DirectorySeparatorChar))
        {
            root += Path.DirectorySeparatorChar;
        }
        var files = new List<ITaskItem>();
        long total = 0;
        using ZipArchive zip = ZipFile.OpenRead(ArchivePath);
        if (zip.Entries.Count > MaxEntries)
        {
            Log.LogError("The asset archive has {0} entries; the limit is {1}.", zip.Entries.Count, MaxEntries);
            return false;
        }
        string? importMapText = null;
        string importMapPath = "";
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/'))
            {
                continue;
            }
            string name = entry.FullName;
            // Untrusted names: an absolute path, a drive, a backslash or a parent segment would write outside the folder.
            if (name.Length == 0 || name[0] == '/' || name.Contains('\\') || name.Contains(':') || name.Contains('\0') || Array.Exists(name.Split('/'), s => s is "" or "." or ".."))
            {
                Log.LogError("The asset archive entry '{0}' is not a safe relative path.", name);
                return false;
            }
            total += entry.Length;
            if (total > MaxTotalBytes)
            {
                Log.LogError("The asset archive unpacks to more than {0} bytes.", MaxTotalBytes);
                return false;
            }
            string target = Path.GetFullPath(Path.Combine(root, name));
            if (!target.StartsWith(root, StringComparison.Ordinal))
            {
                Log.LogError("The asset archive entry '{0}' escapes the output folder.", name);
                return false;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (Stream input = entry.Open())
            using (FileStream output = File.Create(target))
            {
                input.CopyTo(output);
            }
            files.Add(Item(target, name));
            if (name.EndsWith("/importmap.json", StringComparison.Ordinal) && importMapText is null)
            {
                importMapText = File.ReadAllText(target, Encoding.UTF8);
                importMapPath = name[..^"importmap.json".Length];
            }
        }
        if (importMapText is not null)
        {
            string script = importMapPath + "importmap.js";
            string target = Path.Combine(root, script);
            // The map is JSON, which is a JavaScript expression; it is written as the script's text, so no escaping is involved.
            string map = importMapText.Trim();
            string body = RelativeBase
                ? "(function () {\n  var map = " + map + ";\n  // The build wrote absolute URLs under '/" + importMapPath + "'; they become URLs under the same folder next to the document (HTML 8.1.5 document base URL).\n"
                    + "  var root = '/" + importMapPath + "';\n  var base = new URL('" + importMapPath + "', document.baseURI).href;\n"
                    + "  function fix(u) { return u.indexOf(root) === 0 ? base + u.slice(root.length) : u; }\n"
                    + "  function fixAll(o) { var r = {}; Object.keys(o).forEach(function (k) { r[fix(k)] = fix(o[k]); }); return r; }\n"
                    + "  var out = {};\n  if (map.imports) { var im = {}; Object.keys(map.imports).forEach(function (k) { im[k] = fix(map.imports[k]); }); out.imports = im; }\n"
                    + "  if (map.scopes) { var sc = {}; Object.keys(map.scopes).forEach(function (k) { sc[fix(k)] = fixAll(map.scopes[k]); }); out.scopes = sc; }\n"
                    + "  if (map.integrity) { out.integrity = map.integrity; }\n"
                    + "  var s = document.createElement('script');\n  s.type = 'importmap';\n  s.textContent = JSON.stringify(out);\n  document.head.appendChild(s);\n})();\n"
                : "(function () {\n  var s = document.createElement('script');\n  s.type = 'importmap';\n  s.textContent = JSON.stringify(" + importMapText.Trim() + ");\n  document.head.appendChild(s);\n})();\n";
            File.WriteAllText(target, body, new UTF8Encoding(false));
            files.Add(Item(target, script));
        }
        Files = [.. files];
        return true;
    }

    private static TaskItem Item(string fullPath, string relative)
    {
        var item = new TaskItem(fullPath);
        item.SetMetadata("RelativePath", relative);
        return item;
    }
}
