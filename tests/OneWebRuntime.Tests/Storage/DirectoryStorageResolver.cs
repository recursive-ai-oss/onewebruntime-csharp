using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Tests.Storage;

/// <summary>A storage resolver that keeps each area's blobs as files in a folder: what a desktop host would plug in.</summary>
internal sealed class DirectoryStorageResolver(string root) : IStorageResolver
{
    public IStorageArea Resolve(StorageLocation location)
    {
        string dir = Path.Combine(root, location.Kind.ToString(), Sanitize(location.Origin), Sanitize(location.Partition));
        Directory.CreateDirectory(dir);
        return new Area(dir);
    }

    private static string Sanitize(string s)
    {
        var chars = s.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (!char.IsAsciiLetterOrDigit(chars[i]))
            {
                chars[i] = '_';
            }
        }
        return chars.Length == 0 ? "_" : new string(chars);
    }

    private sealed class Area(string dir) : IStorageArea
    {
        public ValueTask<Stream> OpenAsync(string name, StorageMode mode, CancellationToken cancellationToken)
        {
            string path = Path.Combine(dir, name);
            try
            {
                Stream s = mode switch
                {
                    StorageMode.Read => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite),
                    StorageMode.Write => new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite),
                    _ => new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite),
                };
                return ValueTask.FromResult(s);
            }
            catch (FileNotFoundException e)
            {
                return ValueTask.FromException<Stream>(e);
            }
        }

        public ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken)
        {
            string path = Path.Combine(dir, name);
            bool existed = File.Exists(path);
            if (existed)
            {
                File.Delete(path);
            }
            return ValueTask.FromResult(existed);
        }

        public async IAsyncEnumerable<string> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                string n = Path.GetFileName(f);
                if (n.StartsWith(prefix, StringComparison.Ordinal))
                {
                    yield return n;
                }
            }
            await Task.CompletedTask;
        }
    }
}
