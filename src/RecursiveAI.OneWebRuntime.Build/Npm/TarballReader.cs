using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;

namespace RecursiveAI.OneWebRuntime.Build.Npm;

/// <summary>Limits on what one package tarball may expand to. A tarball is untrusted input.</summary>
internal sealed class TarballLimits
{
    public int MaxEntries { get; init; } = 100_000;

    public long MaxFileBytes { get; init; } = 256L * 1024 * 1024;

    public long MaxTotalBytes { get; init; } = 1024L * 1024 * 1024;

    public int MaxPathLength { get; init; } = 1024;
}

/// <summary>Reads an npm package tarball (<c>.tgz</c>) into memory with every path checked. Nothing is written to disk by this class.</summary>
internal static class TarballReader
{
    /// <summary>Reads the regular files of a package tarball. npm packs everything under one top directory (normally <c>package/</c>); it is removed.</summary>
    /// <exception cref="NpmBuildException">A path is absolute or leaves the package (OWRN030), a link points outside the package (OWRN030), or a limit is exceeded (OWRN031).</exception>
    public static SortedDictionary<string, byte[]> Read(byte[] gzip, string packageLabel, TarballLimits? limits = null, ICollection<string>? skippedLinks = null)
    {
        limits ??= new TarballLimits();
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        int entries = 0;
        try
        {
            using var gz = new GZipStream(new MemoryStream(gzip, writable: false), CompressionMode.Decompress);
            using var tar = new TarReader(gz);
            TarEntry? e;
            while ((e = tar.GetNextEntry(copyData: false)) is not null)
            {
                if (++entries > limits.MaxEntries)
                {
                    throw new NpmBuildException("OWRN031", packageLabel + ": the tarball has more than " + limits.MaxEntries + " entries.");
                }

                switch (e.EntryType)
                {
                    case TarEntryType.Directory:
                    case TarEntryType.GlobalExtendedAttributes:
                    case TarEntryType.ExtendedAttributes:
                        continue;
                    case TarEntryType.SymbolicLink:
                    case TarEntryType.HardLink:
                        // Links are never created. A link that points outside the package is a hostile tarball; one that stays inside is dropped.
                        string linkPath = Sanitize(e.Name, limits, packageLabel, out _);
                        if (!LinkStaysInside(linkPath, e.LinkName, e.EntryType == TarEntryType.HardLink))
                        {
                            throw new NpmBuildException("OWRN030", packageLabel + ": the link '" + e.Name + "' points outside the package.");
                        }

                        skippedLinks?.Add(linkPath);
                        continue;
                    case TarEntryType.RegularFile:
                    case TarEntryType.V7RegularFile:
                    case TarEntryType.ContiguousFile:
                        break;
                    default:
                        throw new NpmBuildException("OWRN030", packageLabel + ": the entry '" + e.Name + "' has the unsupported type " + e.EntryType + ".");
                }

                string path = Sanitize(e.Name, limits, packageLabel, out bool hadTop);
                if (!hadTop)
                {
                    continue; // a file directly at the archive root (no package directory) has no place in the package
                }

                if (e.Length > limits.MaxFileBytes)
                {
                    throw new NpmBuildException("OWRN031", packageLabel + ": '" + e.Name + "' is larger than " + limits.MaxFileBytes + " bytes.");
                }

                total = checked(total + e.Length);
                if (total > limits.MaxTotalBytes)
                {
                    throw new NpmBuildException("OWRN031", packageLabel + ": the tarball expands to more than " + limits.MaxTotalBytes + " bytes.");
                }

                Stream? data = e.DataStream;
                var buffer = new byte[data is null ? 0 : (int)e.Length];
                if (data is not null)
                {
                    data.ReadExactly(buffer);
                }

                files[path] = buffer;
            }
        }
        catch (InvalidDataException ex)
        {
            throw new NpmBuildException("OWRN031", packageLabel + ": the tarball is not valid gzip/tar data: " + ex.Message, ex);
        }
        catch (EndOfStreamException ex)
        {
            throw new NpmBuildException("OWRN031", packageLabel + ": the tarball is truncated.", ex);
        }
        catch (IOException ex)
        {
            throw new NpmBuildException("OWRN031", packageLabel + ": the tarball cannot be read: " + ex.Message, ex);
        }

        return files;
    }

    /// <summary>Checks a tar entry name and returns the path inside the package (first segment removed).</summary>
    internal static string Sanitize(string name, TarballLimits limits, string label, out bool hadTop)
    {
        hadTop = true;
        if (name.Length == 0 || name.Length > limits.MaxPathLength || name.Contains('\0', StringComparison.Ordinal) || name.Contains('\\', StringComparison.Ordinal))
        {
            throw new NpmBuildException("OWRN030", label + ": the entry name '" + Printable(name) + "' is not allowed.");
        }

        if (name[0] == '/' || (name.Length > 1 && name[1] == ':'))
        {
            throw new NpmBuildException("OWRN030", label + ": the entry name '" + Printable(name) + "' is absolute.");
        }

        string[] segments = name.TrimEnd('/').Split('/');
        foreach (string s in segments)
        {
            if (s is "" or "." or "..")
            {
                throw new NpmBuildException("OWRN030", label + ": the entry name '" + Printable(name) + "' escapes the package directory.");
            }
        }

        if (segments.Length < 2)
        {
            hadTop = false;
            return string.Join('/', segments);
        }

        return string.Join('/', segments, 1, segments.Length - 1);
    }

    private static bool LinkStaysInside(string linkPath, string target, bool hard)
    {
        if (target.Length == 0 || target[0] == '/' || target.Contains('\\', StringComparison.Ordinal) || target.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        // A symbolic link resolves against its own directory; a hard link names a path from the archive root (with the top directory).
        var stack = new List<string>();
        if (!hard)
        {
            string[] own = linkPath.Split('/');
            for (int i = 0; i < own.Length - 1; i++)
            {
                stack.Add(own[i]);
            }
        }

        foreach (string seg in target.Split('/'))
        {
            if (seg is "" or ".")
            {
                continue;
            }

            if (seg == "..")
            {
                if (stack.Count == 0)
                {
                    return false;
                }

                stack.RemoveAt(stack.Count - 1);
            }
            else
            {
                stack.Add(seg);
            }
        }

        return true;
    }

    private static string Printable(string s)
    {
        string t = s.Length > 120 ? s[..120] + "..." : s;
        var chars = t.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (char.IsControl(chars[i]))
            {
                chars[i] = '?';
            }
        }

        return new string(chars);
    }
}
