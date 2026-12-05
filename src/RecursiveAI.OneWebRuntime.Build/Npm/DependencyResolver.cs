using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Build.Npm;

/// <summary>
/// Resolves root requirements to a lock file: for each request the highest version that satisfies the range, reusing a version
/// already chosen for the same package when it satisfies, so a ranges that overlap share one copy and ones that conflict get nested copies.
/// Dependencies, required peer dependencies and optional dependencies are followed; optional peers are linked only to a copy that is already there.
/// </summary>
internal sealed class DependencyResolver
{
    private readonly IPackageSource _source;
    private readonly DiagnosticBag _diag;
    private readonly Dictionary<string, Packument> _packuments = new(StringComparer.Ordinal);

    public DependencyResolver(IPackageSource source, DiagnosticBag diagnostics)
    {
        _source = source;
        _diag = diagnostics;
    }

    private readonly record struct Request(string Name, string Range, string? From, bool Optional);

    public async Task<Lockfile> ResolveAsync(IReadOnlyDictionary<string, string> roots, Lockfile? previous, CancellationToken ct)
    {
        var result = new Lockfile();
        var chosen = new Dictionary<string, List<VersionInfo>>(StringComparer.Ordinal);
        var expanded = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<Request>();
        var optionalPeers = new List<Request>();

        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in roots)
        {
            sorted[kv.Key] = kv.Value;
        }

        foreach (var (name, range) in sorted)
        {
            queue.Enqueue(new Request(name, range, null, false));
        }

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            Request req = queue.Dequeue();
            VersionInfo? info = await PickAsync(req, chosen, previous, ct).ConfigureAwait(false);
            if (info is null)
            {
                continue;
            }

            if (req.From is null)
            {
                result.Roots[req.Name] = (req.Range, info.VersionText);
            }
            else
            {
                result.Packages[req.From].Dependencies[req.Name] = info.VersionText;
            }

            if (!expanded.Add(info.Key))
            {
                continue;
            }

            string? integrity = Integrity.For(info);
            if (info.Tarball is null || integrity is null)
            {
                throw new NpmBuildException("OWRN021", info.Key + " has no tarball URL or no integrity in the registry metadata; it cannot be verified.");
            }

            result.Packages[info.Key] = new LockPackage { Name = info.Name, Version = info.VersionText, Resolved = info.Tarball, Integrity = integrity };
            foreach (var (dn, dr) in info.Dependencies)
            {
                if (!info.OptionalDependencies.ContainsKey(dn))
                {
                    queue.Enqueue(new Request(dn, dr, info.Key, false));
                }
            }

            foreach (var (dn, dr) in info.OptionalDependencies)
            {
                queue.Enqueue(new Request(dn, dr, info.Key, true));
            }

            foreach (var (dn, dr) in info.PeerDependencies)
            {
                if (info.Dependencies.ContainsKey(dn) || info.OptionalDependencies.ContainsKey(dn))
                {
                    continue;
                }

                if (info.OptionalPeers.Contains(dn))
                {
                    optionalPeers.Add(new Request(dn, dr, info.Key, true));
                }
                else
                {
                    queue.Enqueue(new Request(dn, dr, info.Key, false));
                }
            }
        }

        // An optional peer is satisfied only by a copy somebody else already needs.
        foreach (Request p in optionalPeers)
        {
            if (chosen.TryGetValue(p.Name, out List<VersionInfo>? have) && SemVerRange.TryParse(p.Range, out SemVerRange? range))
            {
                VersionInfo? best = null;
                foreach (VersionInfo v in have)
                {
                    if (range.Satisfies(v.Version) && (best is null || v.Version.CompareTo(best.Version) > 0))
                    {
                        best = v;
                    }
                }

                if (best is not null)
                {
                    result.Packages[p.From!].Dependencies[p.Name] = best.VersionText;
                }
            }
        }

        return result;
    }

    private async Task<VersionInfo?> PickAsync(Request req, Dictionary<string, List<VersionInfo>> chosen, Lockfile? previous, CancellationToken ct)
    {
        string range = req.Range.Trim();
        bool isRange = SemVerRange.TryParse(range, out SemVerRange? parsed);

        if (!isRange && IsNonRegistrySpec(range))
        {
            Report(req, "OWRN013", "'" + req.Name + "' is requested as '" + range + "', which is not an npm registry version or tag; git, file, URL and workspace dependencies are not supported.");
            return null;
        }

        if (isRange && chosen.TryGetValue(req.Name, out List<VersionInfo>? have))
        {
            VersionInfo? reuse = null;
            foreach (VersionInfo v in have)
            {
                if (parsed!.Satisfies(v.Version) && (reuse is null || v.Version.CompareTo(reuse.Version) > 0))
                {
                    reuse = v;
                }
            }

            if (reuse is not null)
            {
                return reuse;
            }
        }

        Packument pack;
        try
        {
            pack = await GetPackumentAsync(req.Name, ct).ConfigureAwait(false);
        }
        catch (NpmBuildException e) when (req.Optional && e.Code == "OWRN012")
        {
            Report(req, "OWRN014", "Optional dependency '" + req.Name + "' was not found and is skipped.");
            return null;
        }

        VersionInfo? pick = null;
        if (!isRange)
        {
            // A dist-tag such as "latest" or "next".
            if (pack.DistTags.TryGetValue(range, out string? tagged) && pack.Versions.TryGetValue(tagged, out VersionInfo? tv))
            {
                pick = tv;
            }
        }
        else
        {
            VersionInfo? locked = null;
            if (previous is not null)
            {
                foreach (LockPackage lp in previous.Packages.Values)
                {
                    if (lp.Name == req.Name && pack.Versions.TryGetValue(lp.Version, out VersionInfo? lv) && parsed!.Satisfies(lv.Version) && (locked is null || lv.Version.CompareTo(locked.Version) > 0))
                    {
                        locked = lv;
                    }
                }
            }

            if (locked is not null)
            {
                pick = locked;
            }
            else if (pack.DistTags.TryGetValue("latest", out string? latest) && pack.Versions.TryGetValue(latest, out VersionInfo? lat) && parsed!.Satisfies(lat.Version))
            {
                pick = lat;
            }
            else
            {
                foreach (VersionInfo v in pack.Versions.Values)
                {
                    if (parsed!.Satisfies(v.Version) && (pick is null || v.Version.CompareTo(pick.Version) > 0))
                    {
                        pick = v;
                    }
                }
            }
        }

        if (pick is null)
        {
            Report(req, "OWRN012", "No version of '" + req.Name + "' satisfies '" + range + "'" + (req.From is null ? "." : " (required by " + req.From + ")."));
            return null;
        }

        if (req.Optional && pick.PlatformRestricted)
        {
            Report(req, "OWRN014", "Optional dependency '" + pick.Key + "' is platform-specific and is skipped.");
            return null;
        }

        if (!chosen.TryGetValue(req.Name, out List<VersionInfo>? list))
        {
            chosen[req.Name] = list = [];
        }

        if (!list.Contains(pick))
        {
            list.Add(pick);
        }

        return pick;
    }

    private void Report(Request req, string code, string message)
    {
        if (req.Optional)
        {
            _diag.Warn(code == "OWRN012" ? "OWRN014" : code, message);
        }
        else
        {
            _diag.Error(code, message);
            throw new NpmBuildException(code, message);
        }
    }

    private static bool IsNonRegistrySpec(string spec) =>
        spec.Contains(':', StringComparison.Ordinal) || spec.Contains('/', StringComparison.Ordinal) || spec.StartsWith('.') || spec.StartsWith('~') && spec.Length > 1 && spec[1] == '/';

    private async Task<Packument> GetPackumentAsync(string name, CancellationToken ct)
    {
        if (_packuments.TryGetValue(name, out Packument? p))
        {
            return p;
        }

        byte[] raw = await _source.GetPackumentAsync(name, ct).ConfigureAwait(false);
        p = Packument.Parse(name, raw);
        _packuments[name] = p;
        return p;
    }
}
