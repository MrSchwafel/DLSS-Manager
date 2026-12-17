using static DLSSManager.Core.LocalizationService;
using System.Text.Json;

namespace DLSSManager.Core;

public sealed record ModVersion(string Label, string Proxy, Guid Snapshot, string ManifestSha256, string? ReleaseTag = null)
{
    public string Display => $"{Label} · {Proxy}";
}

public sealed record ModRevision(string Slot, Guid? Predecessor, ModVersion? Version, bool UpdatesPaused);

public sealed class ManagedModService(FileTransactions transactions, string snapshotStorage, ModIniProfiles? profiles = null)
{
    private sealed record SnapshotFile(string Path, string Sha256);

    public TransactionJournal[] History(Installation game, string executable) =>
        transactions.ModHistory(game.Root, CanonicalExecutable(game, executable));

    public byte[]? InstalledIniBase(Installation game, string executable)
    {
        var version = History(game, executable).FirstOrDefault()?.Mod?.Version;
        if (version is null || TryLoad(version) is not { } snapshot) return null;
        var ini = snapshot.Files.Single(f => f.RelativePath.Equals("dlssg_sm86.ini", StringComparison.OrdinalIgnoreCase));
        return ModIniService.ReadVerified(ini.Source, ini.Sha256);
    }

    public Guid? Install(Installation game, string executable, string frameGeneration, ModPackage package,
        string label, string? releaseTag = null, bool newerOnly = false, CancellationToken token = default,
        bool overwriteUnmanaged = false)
    {
        var slot = CanonicalExecutable(game, executable);
        var history = History(game, executable);
        var current = history.FirstOrDefault();
        if (newerOnly && (current?.Mod is not { UpdatesPaused: false, Version.ReleaseTag: { } currentTag } ||
            !ModDownloadService.IsUpgrade(currentTag, releaseTag)))
            return null;

        var loadedInstalled = current?.Mod?.Version is { } installed ? TryLoad(installed) : null;
        var previous = loadedInstalled ??
            (current?.Mod?.Version is { } missingSnapshot ? ReconstructFromHistory(history, missingSnapshot) : package);
        if (loadedInstalled is not null && current?.Mod?.Version is { } existing && !current.Mod.UpdatesPaused &&
            existing.Label == label && existing.ReleaseTag == releaseTag &&
            StringComparer.OrdinalIgnoreCase.Equals(existing.Proxy, package.Proxy) &&
            previous.Files.Select(f => (f.RelativePath, f.Sha256)).ToHashSet()
                .SetEquals(package.Files.Select(f => (f.RelativePath, f.Sha256))))
            return new ModInstallationService(transactions, profiles).Install(game, executable, frameGeneration,
                previous, previous, token, new(slot, current.Id, existing, false), recordUnchanged: false,
                overwriteUnmanaged: overwriteUnmanaged);
        var version = Save(package, label, releaseTag, token);
        return new ModInstallationService(transactions, profiles).Install(game, executable, frameGeneration, Load(version),
            previous, token, new(slot, current?.Id, version, false), overwriteUnmanaged: overwriteUnmanaged);
    }

    public Guid? Remove(Installation game, string executable, ModPackage? legacy = null,
        CancellationToken token = default)
    {
        var slot = CanonicalExecutable(game, executable);
        var history = History(game, executable);
        var current = history.FirstOrDefault();
        var previous = current?.Mod?.Version is { } installed
            ? TryLoad(installed) ?? ReconstructFromHistory(history, installed)
            : legacy;
        if (previous is null) return null;
        return new ModInstallationService(transactions, profiles).Uninstall(game, executable, previous, token,
            new(slot, current?.Id, null, false));
    }

    public Guid? Restore(Installation game, string executable, string frameGeneration, Guid revision,
        CancellationToken token = default)
    {
        var slot = CanonicalExecutable(game, executable);
        var history = History(game, executable);
        var current = history.FirstOrDefault();
        if (current is null || current.Id == revision) return null;
        var version = history.FirstOrDefault(j => j.Id == revision)?.Mod?.Version
            ?? throw new IOException(GetText("ManagedModService.TheSelectedSM86VersionBelongsToA"));
        var previous = current.Mod!.Version is { } installed
            ? TryLoad(installed) ?? ReconstructFromHistory(history, installed)
            : null;
        return new ModInstallationService(transactions, profiles).Install(game, executable, frameGeneration,
            Load(version), previous, token, new(slot, current.Id, version, true));
    }

    public Guid? ResumeUpdates(Installation game, string executable, CancellationToken token = default)
    {
        var current = History(game, executable).FirstOrDefault();
        if (current?.Mod is not { UpdatesPaused: true, Version: not null } revision) return null;
        return transactions.Apply(game, [], token, mod: new(CanonicalExecutable(game, executable),
            current.Id, revision.Version, false));
    }

    private static string CanonicalExecutable(Installation game, string executable)
    {
        var root = SafePaths.Root(game.Root);
        // SM86 is installed beside the executable, so executables in the same directory share one slot.
        return Path.GetRelativePath(root, Path.GetDirectoryName(SafePaths.Child(root, executable))!);
    }

    private ModVersion Save(ModPackage package, string label, string? releaseTag, CancellationToken token)
    {
        var root = SafePaths.Root(snapshotStorage);
        Directory.CreateDirectory(root);

        if (TryReuseExistingSnapshot(root, package, label, releaseTag, token) is { } reused)
            return reused;

        var id = Guid.NewGuid();
        var directory = SafePaths.Child(root, id.ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            for (var i = 0; i < package.Files.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var file = package.Files[i];
                var path = SafePaths.Child(directory, FormattableString.Invariant($"{i}.bin"));
                if (DurableFiles.CopyAndHash(file.Source, path, token) != file.Sha256)
                    throw new IOException(GetText("ManagedModService.SM86PackageFileChanged", file.RelativePath));
            }
            var manifest = SafePaths.Child(directory, "manifest.json");
            DurableFiles.Json(manifest, package.Files.Select(f => new SnapshotFile(f.RelativePath, f.Sha256)).ToArray());
            return new(label, package.Proxy, id, DurableFiles.Hash(manifest, token)!, releaseTag);
        }
        catch
        {
            SafePaths.DeleteDirectory(directory);
            throw;
        }
    }

    private static ModVersion? TryReuseExistingSnapshot(string root, ModPackage package, string label,
        string? releaseTag, CancellationToken token)
    {
        var desired = package.Files
            .Select(f => (Path: f.RelativePath.Replace('\\', '/'), Sha256: f.Sha256.ToUpperInvariant()))
            .ToArray();
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(dir), "N", out var id)) continue;
            var manifestPath = SafePaths.ResolveChildPath(dir, "manifest.json");
            if (!File.Exists(manifestPath)) continue;
            try
            {
                using var stream = File.Open(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var existing = JsonSerializer.Deserialize<SnapshotFile[]>(stream);
                if (existing is null || existing.Length != desired.Length) continue;
                var match = true;
                for (var i = 0; i < existing.Length; i++)
                {
                    if (!StringComparer.OrdinalIgnoreCase.Equals(existing[i].Path.Replace('\\', '/'), desired[i].Path) ||
                        !StringComparer.OrdinalIgnoreCase.Equals(existing[i].Sha256, desired[i].Sha256) ||
                        !File.Exists(SafePaths.ResolveChildPath(dir, FormattableString.Invariant($"{i}.bin"))))
                    {
                        match = false;
                        break;
                    }
                }
                if (!match) continue;
                return new(label, package.Proxy, id, DurableFiles.Hash(stream, token), releaseTag);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return null;
    }

    private ModPackage? TryLoad(ModVersion version)
    {
        var directory = SafePaths.Child(SafePaths.Root(snapshotStorage), version.Snapshot.ToString("N"));
        var manifest = SafePaths.Child(directory, "manifest.json");
        return File.Exists(manifest) ? Load(version) : null;
    }

    private static ModPackage ReconstructFromHistory(TransactionJournal[] history, ModVersion installed)
    {
        var latest = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var journal in history)
        {
            if (journal.Mod?.Version is null) break;
            var slotDir = Path.GetFullPath(journal.Mod.Slot, journal.Root);
            foreach (var entry in journal.Entries)
            {
                var full = Path.GetFullPath(entry.Path, journal.Root);
                if (!SafePaths.Contains(slotDir, full)) continue;
                var relative = Path.GetRelativePath(slotDir, full).Replace('\\', '/');
                if (!(relative.StartsWith("dlssg_sm86/", StringComparison.OrdinalIgnoreCase) ||
                    relative.Equals("dlssg_sm86.ini", StringComparison.OrdinalIgnoreCase) ||
                    relative.Equals(installed.Proxy, StringComparison.OrdinalIgnoreCase)))
                    continue;
                latest.TryAdd(relative, entry.After);
            }
        }
        var files = latest
            .Where(pair => pair.Value is { Length: 64 })
            .Select(pair => new ModPackageFile(pair.Key, "", pair.Value!))
            .ToArray();
        return new(installed.Proxy, files);
    }

    private ModPackage Load(ModVersion version)
    {
        var directory = SafePaths.Child(SafePaths.Root(snapshotStorage), version.Snapshot.ToString("N"));
        var manifest = SafePaths.Child(directory, "manifest.json");
        using var stream = File.Open(manifest, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (DurableFiles.Hash(stream, CancellationToken.None) != version.ManifestSha256)
            throw new IOException(GetText("ManagedModService.TheSM86PackageBackupChanged"));
        stream.Position = 0;
        var files = JsonSerializer.Deserialize<SnapshotFile[]>(stream)
            ?? throw new IOException(GetText("ManagedModService.TheSM86PackageBackupIsInvalid"));
        return new(version.Proxy, files.Select((file, index) => new ModPackageFile(file.Path,
            SafePaths.Child(directory, FormattableString.Invariant($"{index}.bin")), file.Sha256)).ToArray());
    }
}
