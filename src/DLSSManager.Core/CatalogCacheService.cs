using System.Diagnostics;
using System.Text.Json;

namespace DLSSManager.Core;

public sealed record CatalogCleanupResult(long FreedBytes, int RemovedItems, long RemainingBytes);

public static class CatalogCacheService
{
    public const int DefaultMaxSizeMb = 2048;
    public const int MinMaxSizeMb = 256;
    public const int MaxMaxSizeMb = 102400;
    public const int DefaultMaxDllVersionsPerKind = 3;

    private sealed record UnlockerReleaseRef(string? Tag, string? Hash);

    public static long GetSizeBytes(string catalogRoot)
    {
        if (string.IsNullOrWhiteSpace(catalogRoot) || !Directory.Exists(catalogRoot)) return 0;
        var root = SafePaths.Root(catalogRoot);
        long total = 0;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true
        };
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
        {
            try { total += file.Length; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return total;
    }

    public static CatalogCleanupResult EnforceLimit(
        string catalogRoot,
        long maxBytes,
        string? activeUnlockerDirectory = null,
        IReadOnlyCollection<string>? protectedDllPaths = null,
        CancellationToken token = default,
        int maxDllVersionsPerKind = DefaultMaxDllVersionsPerKind,
        IEnumerable<DllCatalogEntry>? catalogEntries = null)
    {
        if (string.IsNullOrWhiteSpace(catalogRoot) || !Directory.Exists(catalogRoot))
            return new(0, 0, 0);

        var root = SafePaths.Root(catalogRoot);
        long freed = 0;
        var removed = 0;

        // 1. Always prune stale Unlocker package-* extractions, old .zip archives, and leftover .tmp files.
        var unlockerDir = Path.Combine(root, "Unlocker");
        if (Directory.Exists(unlockerDir))
        {
            var activeHash = ReadActiveUnlockerHash(unlockerDir);
            var activeZip = activeHash is null ? null : Path.Combine(unlockerDir, activeHash + ".zip");
            var normalizedActiveDir = NormalizePath(activeUnlockerDirectory);

            foreach (var dir in SafeEnumerateDirectories(unlockerDir))
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(dir);
                if (!name.StartsWith("package-", StringComparison.OrdinalIgnoreCase)) continue;
                if (normalizedActiveDir is not null &&
                    StringComparer.OrdinalIgnoreCase.Equals(NormalizePath(dir), normalizedActiveDir))
                    continue;
                freed += TryDeleteDirectory(dir, ref removed);
            }

            foreach (var file in SafeEnumerateFiles(unlockerDir))
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(file);
                if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    freed += TryDeleteFile(file, ref removed);
                    continue;
                }
                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    (activeZip is null || !StringComparer.OrdinalIgnoreCase.Equals(NormalizePath(file), NormalizePath(activeZip))))
                {
                    freed += TryDeleteFile(file, ref removed);
                }
            }
        }

        // 2. Always prune leftover OptiScaler temporary extraction directories.
        var optiDir = Path.Combine(root, "OptiScaler");
        if (Directory.Exists(optiDir))
        {
            foreach (var dir in SafeEnumerateDirectories(optiDir))
            {
                token.ThrowIfCancellationRequested();
                if (Guid.TryParseExact(Path.GetFileName(dir), "N", out _))
                    freed += TryDeleteDirectory(dir, ref removed);
            }
        }

        var protectedSet = new HashSet<string>(
            (protectedDllPaths ?? []).Select(NormalizePath).OfType<string>(),
            StringComparer.OrdinalIgnoreCase);

        // 3. Keep only the newest N cached DLL versions per kind (preserving pinned batch targets).
        if (maxDllVersionsPerKind > 0)
            freed += PruneOldDllVersionsCore(Path.Combine(root, "DLLs"), maxDllVersionsPerKind, catalogEntries, protectedSet, ref removed, token);

        var remaining = GetSizeBytes(root);
        if (maxBytes <= 0 || remaining <= maxBytes)
            return new(freed, removed, remaining);

        // 4. Enforce maxBytes by evicting oldest re-downloadable cached DLLs first (never touching user imports in Importe\).
        var dllsDir = Path.Combine(root, "DLLs");
        if (Directory.Exists(dllsDir))
        {
            var candidates = SafeEnumerateFiles(dllsDir)
                .Select(path => TryFileInfo(path))
                .OfType<FileInfo>()
                .Where(info => !protectedSet.Contains(NormalizePath(info.FullName)!))
                .OrderBy(info => info.LastWriteTimeUtc)
                .ToArray();

            foreach (var file in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (remaining <= maxBytes) break;
                var delta = TryDeleteFile(file.FullName, ref removed);
                freed += delta;
                remaining = Math.Max(0, remaining - delta);
            }
        }

        // 4. If still over budget and no active Unlocker directory is pinned, remove leftover Unlocker package/zip.
        if (remaining > maxBytes && Directory.Exists(unlockerDir))
        {
            var normalizedActiveDir = NormalizePath(activeUnlockerDirectory);
            foreach (var dir in SafeEnumerateDirectories(unlockerDir))
            {
                token.ThrowIfCancellationRequested();
                if (remaining <= maxBytes) break;
                if (normalizedActiveDir is not null &&
                    StringComparer.OrdinalIgnoreCase.Equals(NormalizePath(dir), normalizedActiveDir))
                    continue;
                var delta = TryDeleteDirectory(dir, ref removed);
                freed += delta;
                remaining = Math.Max(0, remaining - delta);
            }

            if (remaining > maxBytes)
            {
                foreach (var file in SafeEnumerateFiles(unlockerDir))
                {
                    token.ThrowIfCancellationRequested();
                    if (remaining <= maxBytes) break;
                    if (!file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                    var delta = TryDeleteFile(file, ref removed);
                    freed += delta;
                    remaining = Math.Max(0, remaining - delta);
                }
            }
        }

        return new(freed, removed, GetSizeBytes(root));
    }

    public static CatalogCleanupResult ClearRedownloadableCache(
        string catalogRoot,
        string? activeUnlockerDirectory = null,
        IReadOnlyCollection<string>? protectedDllPaths = null,
        CancellationToken token = default) =>
        EnforceLimit(catalogRoot, maxBytes: 1, activeUnlockerDirectory, protectedDllPaths, token);

    private static long PruneOldDllVersionsCore(
        string dllsDir,
        int maxVersionsPerKind,
        IEnumerable<DllCatalogEntry>? catalogEntries,
        HashSet<string> protectedSet,
        ref int removed,
        CancellationToken token)
    {
        if (!Directory.Exists(dllsDir)) return 0;

        var byFileName = new Dictionary<string, (string Kind, Version Version)>(StringComparer.OrdinalIgnoreCase);
        if (catalogEntries is not null)
        {
            foreach (var entry in catalogEntries)
            {
                if (entry.LocalPath is not null) continue;
                var fileName = $"md5-{entry.DllMd5}-{entry.DllName.ToLowerInvariant()}";
                byFileName.TryAdd(fileName, (entry.Kind, entry.Version));
            }
        }

        var entries = new List<(FileInfo Info, string Kind, Version Version)>();
        foreach (var path in SafeEnumerateFiles(dllsDir))
        {
            token.ThrowIfCancellationRequested();
            if (!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            var info = TryFileInfo(path);
            if (info is null) continue;
            if (!TryResolveCachedDll(info.FullName, byFileName, out var kind, out var version)) continue;
            entries.Add((info, kind, version));
        }

        long freed = 0;
        foreach (var group in entries.GroupBy(e => e.Kind, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group
                .OrderByDescending(e => e.Version)
                .ThenByDescending(e => e.Info.LastWriteTimeUtc)
                .ToArray();
            for (var i = maxVersionsPerKind; i < ordered.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var candidate = ordered[i].Info.FullName;
                if (protectedSet.Contains(NormalizePath(candidate)!)) continue;
                freed += TryDeleteFile(candidate, ref removed);
            }
        }
        return freed;
    }

    private static bool TryResolveCachedDll(
        string fullPath,
        Dictionary<string, (string Kind, Version Version)> catalogLookup,
        out string kind,
        out Version version)
    {
        var name = Path.GetFileName(fullPath);
        if (catalogLookup.TryGetValue(name, out var matched))
        {
            kind = matched.Kind;
            version = matched.Version;
            return true;
        }

        kind = "";
        version = new Version(0, 0);
        // Expected pattern: md5-<32hex>-<dllname> or <64hex>-<dllname>
        var dash = name.LastIndexOf('-');
        if (dash <= 0 || dash + 1 >= name.Length) return false;
        var dllName = name[(dash + 1)..];
        if (DllDetectionService.UpscalerKind(dllName) is not { } detectedKind) return false;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(fullPath);
            var parsed = DllVersionService.Parse(info.FileVersion)
                ?? (info.FileVersion is not null ? new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart) : null);
            if (parsed is null) return false;
            kind = detectedKind;
            version = parsed;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? ReadActiveUnlockerHash(string unlockerDir)
    {
        var manifest = Path.Combine(unlockerDir, "release.json");
        if (!File.Exists(manifest)) return null;
        try
        {
            var info = JsonSerializer.Deserialize<UnlockerReleaseRef>(File.ReadAllText(manifest));
            return info?.Hash is { Length: 64 } hash && hash.All(Uri.IsHexDigit) ? hash.ToUpperInvariant() : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string path)
    {
        try { return Directory.EnumerateDirectories(path).ToArray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string path)
    {
        try { return Directory.EnumerateFiles(path).ToArray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static FileInfo? TryFileInfo(string path)
    {
        try { return new FileInfo(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static long TryDeleteFile(string path, ref int removed)
    {
        try
        {
            if (SafePaths.Attributes(path) is not { } attr || attr.HasFlag(FileAttributes.ReparsePoint))
                return 0;
            var size = new FileInfo(path).Length;
            SafePaths.ClearReadOnly(path);
            File.Delete(path);
            removed++;
            return size;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static long TryDeleteDirectory(string path, ref int removed)
    {
        try
        {
            if (SafePaths.Attributes(path) is not { } attr || attr.HasFlag(FileAttributes.ReparsePoint))
                return 0;
            var size = GetSizeBytes(path);
            SafePaths.DeleteDirectory(path);
            removed++;
            return size;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (ArgumentException) { return path; }
    }
}
