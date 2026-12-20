using System.Text.Json;

namespace DLSSManager.Core;

public sealed record TrackedDllSwap(
    string GamePath,
    string RelativeDllPath,
    string Kind,
    string AppliedVersion,
    string AppliedSha256,
    DateTimeOffset AppliedAtUtc);

public sealed record PatchedDllNotice(
    TrackedDllSwap Tracked,
    string FullDllPath,
    string? CurrentVersion,
    string? CurrentSha256);

public sealed class PatchGuardService(string storage)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string path = Path.Combine(SafePaths.Root(storage), "patch-guard.json");

    public TrackedDllSwap[] Load()
    {
        if (!File.Exists(path)) return [];
        try
        {
            return JsonSerializer.Deserialize<TrackedDllSwap[]>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public void RecordSwap(string gamePath, string dllFullPath, string kind, string version, string sha256)
    {
        if (string.IsNullOrWhiteSpace(gamePath) || string.IsNullOrWhiteSpace(dllFullPath) ||
            string.IsNullOrWhiteSpace(sha256)) return;

        var root = SafePaths.Root(gamePath);
        var rel = NormalizeRel(root, dllFullPath);
        if (rel is null) return;

        var all = Load().Where(x => !(SamePath(x.GamePath, root) &&
            x.RelativeDllPath.Equals(rel, StringComparison.OrdinalIgnoreCase))).ToList();
        all.Add(new TrackedDllSwap(root, rel, kind, version, sha256, DateTimeOffset.UtcNow));
        Save(all);
    }

    public void RemoveDll(string gamePath, string dllFullPath)
    {
        if (string.IsNullOrWhiteSpace(gamePath) || string.IsNullOrWhiteSpace(dllFullPath)) return;
        var root = SafePaths.Root(gamePath);
        var rel = NormalizeRel(root, dllFullPath);
        if (rel is null) return;

        var all = Load();
        var filtered = all.Where(x => !(SamePath(x.GamePath, root) &&
            x.RelativeDllPath.Equals(rel, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (filtered.Length != all.Length) Save(filtered);
    }

    public void RemoveGame(string gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return;
        var root = SafePaths.Root(gamePath);
        var all = Load();
        var filtered = all.Where(x => !SamePath(x.GamePath, root)).ToArray();
        if (filtered.Length != all.Length) Save(filtered);
    }

    public PatchedDllNotice[] DetectPatchedDlls(ScanGame game)
    {
        var tracked = Load().Where(x => SamePath(x.GamePath, game.Root.Path)).ToArray();
        if (tracked.Length == 0) return [];

        var notices = new List<PatchedDllNotice>();
        foreach (var entry in tracked)
        {
            var expectedFull = SafePaths.Child(game.Root.Path, entry.RelativeDllPath);
            var current = game.Dlls.FirstOrDefault(d => SamePath(d.Path, expectedFull));
            if (current?.Metadata is null) continue;
            if (!string.Equals(current.Metadata.Sha256, entry.AppliedSha256, StringComparison.OrdinalIgnoreCase))
            {
                notices.Add(new PatchedDllNotice(entry, current.Path, current.Version, current.Metadata.Sha256));
            }
        }
        return [.. notices];
    }

    /// <summary>
    /// Refreshes the sibling .bak file to the newly patched original DLL so the user can still restore
    /// the post-patch original after re-applying their preferred DLL version.
    /// </summary>
    public static bool RefreshBackupToPatchedOriginal(string dllFullPath)
    {
        if (string.IsNullOrWhiteSpace(dllFullPath) || !File.Exists(dllFullPath)) return false;
        SafePaths.RejectLinks(dllFullPath);
        var backup = dllFullPath + ".bak";
        if (File.Exists(backup))
        {
            SafePaths.RejectLinks(backup);
            var attrs = File.GetAttributes(backup);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(backup, attrs & ~FileAttributes.ReadOnly);
        }
        File.Copy(dllFullPath, backup, overwrite: true);
        return true;
    }

    private void Save(IReadOnlyCollection<TrackedDllSwap> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(entries, Json));
        File.Move(temp, path, overwrite: true);
    }

    private static string? NormalizeRel(string root, string fullPath)
    {
        var rel = Path.GetRelativePath(root, Path.GetFullPath(fullPath));
        if (Path.IsPathRooted(rel) || rel.StartsWith("..", StringComparison.Ordinal)) return null;
        return rel.Replace('/', '\\');
    }

    private static bool SamePath(string a, string b) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a))
            .Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}
