using static DLSSManager.Core.LocalizationService;
using DLSSManager.Core;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;

namespace DLSSManager.App;

public sealed partial class LibraryViewModel
{
    private string catalogFilter = "All";
    private string catalogSearch = "";
    private long catalogCacheBytes;
    private string maxLocalCatalogSizeMbText = CatalogCacheService.DefaultMaxSizeMb.ToString();

    public string MaxLocalCatalogSizeMbText
    {
        get => maxLocalCatalogSizeMbText;
        set => Set(ref maxLocalCatalogSizeMbText, value);
    }

    public int MaxLocalCatalogSizeMb => settings.MaxLocalCatalogSizeMb <= 0
        ? 0
        : Math.Clamp(settings.MaxLocalCatalogSizeMb, CatalogCacheService.MinMaxSizeMb, CatalogCacheService.MaxMaxSizeMb);

    public string CatalogCacheSummary => MaxLocalCatalogSizeMb == 0
        ? GetText("Catalog.CacheSizeUnlimited", catalogCacheBytes / 1048576d)
        : GetText("Catalog.CacheSizeWithLimit", catalogCacheBytes / 1048576d, MaxLocalCatalogSizeMb);

    public string ClearCatalogCacheLabel => GetText("Catalog.ClearCatalogCacheMB", catalogCacheBytes / 1048576d);

    public ICommand SaveCatalogLimit { get; private set; } = null!;
    public ICommand ClearCatalogCache { get; private set; } = null!;

    private void InitializeCatalogCacheCommands()
    {
        SaveCatalogLimit = new Command(() => RunAsync(async token =>
        {
            if (!int.TryParse(MaxLocalCatalogSizeMbText.Trim(), out var mb) ||
                (mb != 0 && (mb < CatalogCacheService.MinMaxSizeMb || mb > CatalogCacheService.MaxMaxSizeMb)))
                throw new ArgumentException(GetText("Catalog.EnterACatalogLimitBetweenAndMb",
                    CatalogCacheService.MinMaxSizeMb, CatalogCacheService.MaxMaxSizeMb));
            await SaveSettingsAsync(settings with { MaxLocalCatalogSizeMb = mb }, token);
            MaxLocalCatalogSizeMbText = mb.ToString();
            var cleanup = await EnforceCatalogCacheLimitAsync(token);
            Toast = Status = cleanup.FreedBytes > 0
                ? Message("Catalog.CacheCleanedFreedMB", cleanup.FreedBytes / 1048576d)
                : Message("Catalog.SavedCatalogLimit");
        }), () => !IsBusy);

        ClearCatalogCache = new Command(() => RunAsync(async token =>
        {
            var result = await Task.Run(() => CatalogCacheService.ClearRedownloadableCache(
                Path.Combine(storage, "Katalog"),
                activeUnlockerDirectory: modPackageDirectory,
                protectedDllPaths: PinnedBatchDllPaths(),
                token: token), token);
            catalogCacheBytes = result.RemainingBytes;
            NotifyCatalogCacheUi();
            await LoadCatalogAsync(onlineCatalog, token);
            Toast = Status = result.RemovedItems == 0
                ? Message("Catalog.CacheAlreadyClean")
                : Message("Catalog.CacheCleanedFreedMB", result.FreedBytes / 1048576d);
        }), () => !IsBusy && catalogCacheBytes > 0);
    }

    private string[] PinnedBatchDllPaths()
    {
        var targets = settings.BatchTargets;
        if (targets is not { Length: > 0 }) return [];
        var downloader = Downloader();
        return CatalogEntries
            .Where(entry => entry.LocalPath is null && targets.Any(t =>
                t.Kind == entry.Kind && t.Version == entry.Version && t.CatalogHash == CatalogIdentity(entry)))
            .Select(downloader.CachedPath)
            .OfType<string>()
            .ToArray();
    }

    private void NotifyCatalogCacheUi()
    {
        Notify(nameof(MaxLocalCatalogSizeMb));
        Notify(nameof(CatalogCacheSummary));
        Notify(nameof(ClearCatalogCacheLabel));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task<CatalogCleanupResult> EnforceCatalogCacheLimitAsync(CancellationToken token)
    {
        var catalogRoot = Path.Combine(storage, "Katalog");
        var limitBytes = MaxLocalCatalogSizeMb <= 0 ? 0L : MaxLocalCatalogSizeMb * 1024L * 1024L;
        var protectedPaths = PinnedBatchDllPaths();
        var result = await Task.Run(() => CatalogCacheService.EnforceLimit(
            catalogRoot,
            limitBytes,
            activeUnlockerDirectory: modPackageDirectory,
            protectedDllPaths: protectedPaths,
            token: token,
            maxDllVersionsPerKind: CatalogCacheService.DefaultMaxDllVersionsPerKind,
            catalogEntries: onlineCatalog), token);
        catalogCacheBytes = result.RemainingBytes;
        if (result.RemovedItems > 0 && CatalogEntries.Length > 0)
        {
            var downloader = Downloader();
            CatalogEntries = CatalogEntries.Select(entry => entry.LocalPath is null && entry.Sha256 is not null &&
                downloader.CachedPath(entry) is null ? entry with { Sha256 = null } : entry).ToArray();
        }
        NotifyCatalogCacheUi();
        return result;
    }

    public string CatalogFilter
    {
        get => catalogFilter;
        set
        {
            if (catalogFilter == value) return;
            Set(ref catalogFilter, value);
            Notify(nameof(CatalogRows));
        }
    }

    public string CatalogSearch
    {
        get => catalogSearch;
        set
        {
            Set(ref catalogSearch, value);
            Notify(nameof(CatalogRows));
        }
    }

    public DllCatalogView.Row[] CatalogRows
    {
        get
        {
            var search = CatalogSearch.Trim();
            return CatalogEntries.Where(entry => CatalogFilter switch
                {
                    "SR" or "FG" => entry.Kind == CatalogFilter,
                    "Local" => entry.Availability == "Lokal",
                    "Online" => entry.Availability == "Online",
                    _ => true
                })
                .Where(entry => search.Length == 0 || entry.Version.ToString().Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    entry.Sha256?.Contains(search, StringComparison.OrdinalIgnoreCase) == true ||
                    entry.DllMd5.Contains(search, StringComparison.OrdinalIgnoreCase))
                .Select(entry => new DllCatalogView.Row(entry, settings.BatchTargets?.Any(target =>
                    target.Kind == entry.Kind && target.Version == entry.Version &&
                    target.CatalogHash == CatalogIdentity(entry)) == true))
                .ToArray();
        }
    }

    internal void CopyCatalogHash(string hash)
    {
        try
        {
            Clipboard.SetText(hash);
            Toast = Status = Message("Catalog.SHACopied");
        }
        catch (ExternalException)
        {
            Toast = Status = Message("Catalog.CouldNotCopySHATheClipboardIs");
        }
    }

    public string CatalogCounts
    {
        get
        {
            var local = CatalogEntries.Count(entry => entry.Availability == "Lokal");
            return GetText("Catalog.LocalOnline", local, CatalogEntries.Length - local);
        }
    }

    public string UnlockerCacheLabel => $"FG & MFG Unlocker: {modReleaseTag ?? GetText("Catalog.NoPackage")}";
    internal Task OpenUnlockerReleasesAsync() =>
        RunAsync(_ => OpenShell("https://github.com/sdli1995/dlssg_for_sm86/releases"));

    private static string? CatalogIdentity(DllCatalogEntry entry) =>
        entry.LocalPath is null ? entry.DllMd5 : entry.Sha256;

    internal static bool CanPinCatalogEntry(DllCatalogEntry entry) =>
        entry.Availability == "Lokal" && entry.Kind is "SR" or "FG" or "RR" or "XeSS" or "FSR" &&
        !string.IsNullOrEmpty(CatalogIdentity(entry));

    internal Task PinCatalogEntryAsync(DllCatalogEntry entry) => RunAsync(async token =>
    {
        if (!CanPinCatalogEntry(entry)) return;
        var targets = (settings.BatchTargets ?? []).Where(target => target.Kind != entry.Kind);
        await SaveSettingsAsync(settings with
        {
            BatchTargets = [.. targets, new(entry.Kind, entry.Version, CatalogIdentity(entry)!)]
        }, token);
        Toast = Status = Message("Catalog.SavedAsABatchTarget", entry.Kind, entry.Version);
    });

    internal Task DownloadCatalogEntriesAsync(IReadOnlyList<DllCatalogEntry> entries) => RunAsync(async token =>
    {
        var pending = entries.Where(entry => entry.Availability == "Online").Distinct().ToArray();
        if (pending.Length == 0) return;
        var downloader = Downloader();
        var cached = new Dictionary<DllCatalogEntry, DllCatalogEntry>();
        var notes = new List<string>();
        try
        {
            for (var i = 0; i < pending.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var entry = pending[i];
                Status = Message("Catalog.DownloadingAndVerifying", i + 1, pending.Length, entry.Kind, entry.Version);
                try
                {
                    var result = await Task.Run(async () =>
                    {
                        var path = await downloader.GetAsync(entry, token);
                        return (Path: path, DllDownloadService.VerifyCatalogFile(path, entry, token).Sha256);
                    }, token);
                    cached.Add(entry, entry with { Sha256 = result.Sha256 });
                    notes.Add(result.Path);
                }
                catch (Exception error) when (IsPackageFailure(error) ||
                    error is OperationCanceledException && !token.IsCancellationRequested)
                {
                    notes.Add($"{entry.Kind} {entry.Version}: {error.Message}");
                }
                Percent = (i + 1) * 100d / pending.Length;
            }
            Status = Message("Catalog.DLLsVerifiedAndAvailableLocally", cached.Count, pending.Length) +
                (cached.Count < pending.Length ? Message("Catalog.SeeNotesAndDiagnosticsForDetails") : "");
        }
        finally
        {
            if (cached.Count > 0)
                CatalogEntries = CatalogEntries.Select(entry => cached.GetValueOrDefault(entry, entry)).ToArray();
            Notes = [.. notes.Select(message => (LocalizedText)message)];
            try { await EnforceCatalogCacheLimitAsync(CancellationToken.None); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { Notes = [.. Notes, Message("Catalog.CacheCleanupFailed", e.Message)]; }
        }
    });
}
