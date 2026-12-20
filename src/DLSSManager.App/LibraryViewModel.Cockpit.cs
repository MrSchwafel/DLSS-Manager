using static DLSSManager.Core.LocalizationService;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using DLSSManager.Core;
using Microsoft.Win32;

namespace DLSSManager.App;

public sealed partial class LibraryViewModel
{
    private const string ProjectUrl = "https://github.com/MrSchwafel/DLSS-Manager";
    private const string UnlockerName = "FG & MFG Unlocker";
    private string optiProxy = "version.dll";
    private readonly HashSet<string> driftedGames = new(StringComparer.OrdinalIgnoreCase);
    private LocalizedText drsStatus = Message("Cockpit.CheckingNVIDIADRS");
    private LocalizedText releaseStatus = "";
    private bool modUpdatesAvailable;
    private ModVersion? unlocker;
    private bool unlockerUpdatesPaused;
    private string? optiInstalledProxy;
    private string? modSettingsRoot;
    private (string GamePath, string Message)? lastUnlockerError;
    private string? currentOperationStep;
    private string? currentOperationTarget;
    private int modCockpitVersion;

    private sealed class OperationTiming(string operation)
    {
        private readonly Stopwatch total = Stopwatch.StartNew();
        private readonly List<(string Phase, long Ms)> phases = [];

        public T Measure<T>(string phase, Func<T> action)
        {
            var sw = Stopwatch.StartNew();
            try { return action(); }
            finally
            {
                sw.Stop();
                lock (phases) phases.Add((phase, sw.ElapsedMilliseconds));
            }
        }

        public async Task MeasureAsync(string phase, Func<Task> action)
        {
            var sw = Stopwatch.StartNew();
            try { await action(); }
            finally
            {
                sw.Stop();
                lock (phases) phases.Add((phase, sw.ElapsedMilliseconds));
            }
        }

        public string Summary()
        {
            string breakdown;
            lock (phases) breakdown = string.Join(", ", phases.Select(p => $"{p.Phase} {p.Ms}ms"));
            return $"{operation}: {total.ElapsedMilliseconds}ms" + (breakdown.Length > 0 ? $" ({breakdown})" : "");
        }

        public void Log() => Debug.WriteLine($"[DLSSManager.Perf] {Summary()}");
    }

    private IProgress<DownloadProgress> CreateThrottledTransferProgress(CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        var lastTickMs = -100L;
        var lastPercent = -1;
        string? lastPhase = null;
        return new Progress<DownloadProgress>(p =>
        {
            if (active?.Token != token || token.IsCancellationRequested) return;
            var pct = p.TotalBytes > 0 ? (int)Math.Clamp(p.BytesTransferred * 100 / p.TotalBytes, 0, 100) : -1;
            var now = clock.ElapsedMilliseconds;
            if (p.Phase == lastPhase && pct == lastPercent && now - lastTickMs < 75) return;
            if (p.Phase == lastPhase && pct >= 0 && pct < 100 && now - lastTickMs < 75) return;
            lastTickMs = now;
            lastPercent = pct;
            lastPhase = p.Phase;
            if (pct >= 0)
            {
                Indeterminate = false;
                Percent = pct;
            }
            else
            {
                Indeterminate = true;
            }
        });
    }

    private sealed class OperationStepException(string step, string? targetPath, Exception inner, bool rolledBack = false)
        : IOException(inner.Message, inner)
    {
        public string Step { get; } = step;
        public string? TargetPath { get; } = targetPath;
        public bool RolledBack { get; } = rolledBack;
    }

    public bool HasUnlockerProxies => ModProxies.Length > 0;
    public string[] OptiProxies { get; } = ["version.dll", "dxgi.dll", "winmm.dll", "d3d12.dll"];
    public string OptiProxy { get => optiProxy; set => Set(ref optiProxy, value); }
    public string CatalogBadge => (CatalogEntries.Count(e => e.Availability == "Lokal") +
        (modPackageDirectory is null ? 0 : 1)).ToString();
    public bool ModUpdatesAvailable { get => modUpdatesAvailable; private set => Set(ref modUpdatesAvailable, value); }
    public LocalizedText ReleaseStatus { get => releaseStatus; private set => Set(ref releaseStatus, value); }
    public string BackupBadge => Backups.Length.ToString();
    public string LastScanLabel => lastScan is { } scan
        ? GetText("Cockpit.LastScanAt", scan.Date == DateTime.Today ? GetText("Cockpit.Today") : scan.ToString("d", Culture), scan) : "—";
    public string CatalogSummary => GetText("Cockpit.CatalogSRFG", HighestLocal("SR"), HighestLocal("FG"));
    public bool HasUpdateDrift => driftedGames.Count > 0;
    public string LibraryHealth => HasUpdateDrift ? GetText("Cockpit.UpdatesAvailableGames", driftedGames.Count) :
        GetText("Cockpit.GamesModified", allGames.Length, allGames.Count(g => g.Modified));
    public string DrsStatus => drsStatus.Text;
    public string UnlockerStatus => unlocker is { } version ? GetText("Cockpit.FGMFGInstalled", version.Display) + (unlockerUpdatesPaused ? GetText("Cockpit.UpdatesPaused") : "") :
        SelectedLibraryGame?.Inventory?.Dlls.Any(d => d.ModComponent) == true ? GetText("Cockpit.ModFilesDetected") : GetText("Cockpit.NotInstalled");
    public bool UnlockerInstalled => unlocker is not null;
    public bool UnlockerHasFiles => UnlockerInstalled || SelectedLibraryGame?.Inventory?.Dlls.Any(d => d.ModComponent) == true;
    public string UnlockerBadge => UnlockerInstalled ? GetText("Drivers.Installed") : UnlockerHasFiles ? GetText("Cockpit.Detected") : GetText("Cockpit.Missing");
    public string UnlockerInstallLabel => UnlockerHasFiles
        ? GetText("Cockpit.Reinstall") : GetText("Cockpit.Install");
    public bool HasUnlockerError => SelectedLibraryGame is { } row &&
        lastUnlockerError is { } err && SamePath(row.Path, err.GamePath);
    public string? UnlockerHint
    {
        get
        {
            if (HasUnlockerError) return lastUnlockerError!.Value.Message;
            if (SelectedLibraryGame is not { } row) return null;
            if (row.Inventory is null) return GetText("Cockpit.UnlockerHintScanRequired");
            if (ExecutableFor(row.Inventory) is null) return GetText("Cockpit.UnlockerHintSelectExe");
            if (!UnlockerInstalled && !row.Inventory.Dlls.Any(d => d.Kind == "FG" && !d.ModComponent && CanReplace(d)))
                return GetText("Cockpit.UnlockerHintNoNativeFg");
            return null;
        }
    }
    public bool HasUnlockerHint => !string.IsNullOrEmpty(UnlockerHint);
    public string? UnlockerInstallToolTip
    {
        get
        {
            if (SelectedLibraryGame?.Inventory is { } game && ExecutableFor(game) is { } exe &&
                game.Dlls.Any(d => d.Kind == "FG" && !d.ModComponent && CanReplace(d)))
            {
                var folder = Path.GetDirectoryName(exe) ?? game.Root.Path;
                var proxy = SelectedModProxy ?? unlocker?.Proxy ?? ModPackage.DefaultProxies[0];
                return GetText("Cockpit.UnlockerInstallReadyToolTip", folder, proxy);
            }
            return UnlockerHint;
        }
    }

    public ICommand QuickScan { get; private set; } = null!;
    public ICommand ClearSearch { get; private set; } = null!;
    public ICommand CopyProfile { get; private set; } = null!;
    public ICommand OpenBackupFolder { get; private set; } = null!;
    public ICommand ChooseDataFolder { get; private set; } = null!;
    public ICommand ClearShaderCache { get; private set; } = null!;
    public ICommand OpenProject { get; private set; } = null!;
    public ICommand CheckModReleases { get; private set; } = null!;
    public ICommand InstallUnlocker { get; private set; } = null!;
    public ICommand UpdateLibraryUnlocker { get; private set; } = null!;
    public ICommand RemoveUnlocker { get; private set; } = null!;

    private void InitializeCockpitCommands()
    {
        InitializeSystemCommands();
        InitializeIniCommands();
        InitializeAutoUpdateCommands();
        QuickScan = new Command(ScanLibraryAsync, () => !IsBusy);
        ClearSearch = new Command(() => { LibraryQuery = ""; return Task.CompletedTask; }, () => LibraryQuery.Length > 0);
        CopyProfile = new Command(() => RunAsync(CopyProfileAsync), HasGame);
        OpenBackupFolder = new Command(() => RunAsync(_ => OpenShell(Path.Combine(storage, "Backups"))), () => !IsBusy);
        ChooseDataFolder = new Command(() => RunAsync(_ => ChangeDataFolderAsync()), () => !IsBusy && DataFolders.CanChoose);
        ClearShaderCache = new Command(() => RunAsync(ClearShaderCacheAsync), () => !IsBusy);
        OpenProject = new Command(() => RunAsync(_ => OpenShell(ProjectUrl)), () => !IsBusy);
        CheckModReleases = new Command(() => RunAsync(t => CheckModReleasesAsync(t, true)), () => !IsBusy);
        InstallUnlocker = new Command(() => ChangeLibraryUnlocker(false), CanInstallLibraryUnlocker);
        UpdateLibraryUnlocker = new Command(() => ChangeLibraryUnlocker(false, newerOnly: true),
            () => CanInstallLibraryUnlocker() && unlocker?.ReleaseTag is not null && !unlockerUpdatesPaused);
        RemoveUnlocker = new Command(() => ChangeLibraryUnlocker(true), () => CanChangeLibraryUnlocker() && UnlockerInstalled);
    }

    private void DetectUpdateDrift(IEnumerable<ScanGame> scanned)
    {
        foreach (var game in scanned)
        {
            if (!inventories.TryGetValue(game.Root.Path, out var previous)) continue;
            if (previous.Dlls.Any(before => before.HasOriginalBackup && before.Metadata is not null &&
                !game.Dlls.Any(after => SamePath(after.Path, before.Path) && after.Metadata?.Sha256 == before.Metadata.Sha256)))
                driftedGames.Add(game.Root.Path);
        }
        Notify(nameof(HasUpdateDrift));
        Notify(nameof(LibraryHealth));
    }

    private string HighestLocal(string kind) => CatalogEntries.FirstOrDefault(e => e.Kind == kind && e.Availability == "Lokal")?.Version.ToString() ?? "—";

    private void NotifyCatalogSummary()
    {
        Notify(nameof(CatalogBadge));
        Notify(nameof(CatalogSummary));
    }

    private async Task<int> AddLauncherDiscoveriesAsync(ScanGame[] scanned, CancellationToken token)
    {
        var discoveries = scanned.Where(g => IsLauncherSource(g.Root.Launcher) &&
            !LauncherDiscovery.IsKnownLauncherTool(g.Root.Title, Path.GetFileName(Path.TrimEndingDirectorySeparator(g.Root.Path))))
            .DistinctBy(g => g.Root.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        var fresh = discoveries.Where(g => !allGames.Any(r => SamePath(r.Path, g.Root.Path)))
            .Select(g => new LibraryRow(g.Root.Title, g.Root.Path, settings.DefaultProxy,
                GameExecutableSelection.FromScan(g) ?? "", Id: Guid.NewGuid(), Launcher: g.Root.Launcher)).ToArray();
        var updated = allGames.Where(row => !IsNonGameLauncherEntry(row)).Select(row =>
        {
            if (row.Ignored) return row;
            var game = scanned.FirstOrDefault(g => SamePath(row.Path, g.Root.Path));
            if (game is null) return row;

            var next = row;
            if (next.Executable.Length == 0 && GameExecutableSelection.FromScan(game) is { } executable)
                next = next with { Executable = executable };

            var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(next.Path));
            if (folderName.Length > 0 &&
                next.Title.Equals(folderName, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(game.Root.Title) &&
                !game.Root.Title.Equals(folderName, StringComparison.OrdinalIgnoreCase))
            {
                next = next with { Title = game.Root.Title };
            }
            return next;
        }).ToArray();
        if (fresh.Length > 0 || !updated.SequenceEqual(allGames)) await SaveGamesAsync([.. updated, .. fresh], token);
        return fresh.Length;
    }

    private static bool IsNonGameLauncherEntry(LibraryRow row) => IsXboxSaveEntry(row) ||
        IsLauncherSource(row.Launcher) && LauncherDiscovery.IsKnownLauncherTool(row.Title,
            Path.GetFileName(Path.TrimEndingDirectorySeparator(row.Path)));

    private static bool IsXboxSaveEntry(LibraryRow row) => row.Launcher is "Xbox" or "Xbox / Game Pass" &&
        row.Executable.Length == 0 && row.Title.Equals("GameSave", StringComparison.OrdinalIgnoreCase) &&
        WindowsLauncherDiscovery.IsXboxSaveEntry(row.Path);

    private static bool IsLauncherSource(string launcher) => launcher is "Steam" or "Epic" or "Ubisoft Connect" or "Ubisoft" or "GOG" or "Xbox" or "Xbox / Game Pass";

    private Task ChangeDataFolderAsync()
    {
        var dialog = new OpenFolderDialog { Title = GetText("Cockpit.ChooseDataFolder"), InitialDirectory = storage };
        if (dialog.ShowDialog(Application.Current.MainWindow) != true || SamePath(storage, dialog.FolderName))
            return Task.CompletedTask;
        if (!Confirm(GetText("Cockpit.ChangeDataFolder"), GetText("Cockpit.TheFolderWillBeUsedTheNext", dialog.FolderName)))
            return Task.CompletedTask;
        DataFolders.Choose(dialog.FolderName);
        Toast = Status = Message("Cockpit.DataFolderSavedRestartDLSSManager");
        return Task.CompletedTask;
    }

    private async Task CopyProfileAsync(CancellationToken token)
    {
        var row = SelectedLibraryGame!;
        var installedUnlocker = unlocker;
        var installedOptiProxy = optiInstalledProxy;
        uint? preset = null;
        if (row.Executable.Length > 0)
        {
            try { preset = await Task.Run(() => NvidiaProfiles.Read(ProfileExecutable(row)), token); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.ExternalException) { }
        }
        var json = JsonSerializer.Serialize(new
        {
            game = row.Title,
            launcher = row.DisplayLauncher,
            unlocker = installedUnlocker is { } version ? new { version = version.Display, proxy = version.Proxy } : null,
            optiScaler = row.ManagedOpti || row.Inventory?.OptiScalerPresent == true ? new { proxy = installedOptiProxy } : null,
            dlls = row.Inventory?.Dlls.Where(d => !d.ModComponent && d.Kind is "SR" or "FG" or "RR" or "XeSS" or "FSR")
                .Select(d => new { file = Path.GetFileName(d.Path), version = d.Version }),
            dlssPreset = preset is null ? null : Presets.FirstOrDefault(p => p.Value == preset)?.Label ?? preset.ToString()
        }, new JsonSerializerOptions { WriteIndented = true });
        Clipboard.SetText(json);
        Toast = Status = Message("Cockpit.CopiedProfileAsJSON");
    }

    private async Task ClearShaderCacheAsync(CancellationToken token)
    {
        var result = await Task.Run(() =>
        {
            long bytes = 0;
            var skipped = 0;
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NVIDIA");
            foreach (var name in new[] { "DXCache", "GLCache" })
            {
                var path = SafePaths.Root(Path.Combine(root, name));
                if (!Directory.Exists(path)) continue;
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
                foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        SafePaths.RejectLinks(file.FullName);
                        var size = file.Length;
                        file.Delete();
                        bytes += size;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; }
                }
            }
            return (bytes, skipped);
        }, token);
        Toast = Status = Message("Cockpit.NVIDIAShaderCacheFreedN2MiB", result.bytes / 1048576d) +
            (result.skipped > 0 ? Message("Cockpit.SkippedFiles", result.skipped) : ".");
    }

    private static string? ResolveProxy(Installation game, string executable, string preferred, IEnumerable<string> supported,
        string? owned = null, string? optiScalerProxy = null)
    {
        var directory = Path.GetDirectoryName(SafePaths.Child(game.Root, executable))!;
        bool Free(string name) => name.Equals(owned, StringComparison.OrdinalIgnoreCase) ||
            SafePaths.Attributes(SafePaths.Child(directory, name)) is null;
        if (Free(preferred)) return preferred;
        var alternative = supported.FirstOrDefault(Free);
        var usedByOpti = optiScalerProxy is not null && preferred.Equals(optiScalerProxy, StringComparison.OrdinalIgnoreCase);
        var message = GetText(usedByOpti ? "Cockpit.IsUsedByOptiScaler" : "Cockpit.IsAlreadyInUseInTheGame", preferred);
        if (alternative is null)
        {
            ConfirmationDialog.Show(Application.Current.MainWindow, message + GetText("Cockpit.NoSupportedProxyNameIsAvailable"), GetText("Cockpit.ProxyConflict"));
            return null;
        }
        return Confirm(GetText("Cockpit.ProxyConflict"), GetText("Cockpit.InstallWith", message, alternative)) ? alternative : null;
    }

    private string? DetectOptiProxyInDirectory(Installation game, string exe, string directory)
    {
        if (InstalledOpti(game, exe) is { } journal &&
            new OptiScalerService(CreateTransactions()).InstalledProxy(journal) is { } tracked)
            return Path.GetFileName(tracked);
        if (!File.Exists(SafePaths.Child(directory, "OptiScaler.ini")) &&
            !File.Exists(SafePaths.Child(directory, "OptiScaler.dll")))
            return null;
        foreach (var candidate in OptiProxies)
        {
            var path = SafePaths.Child(directory, candidate);
            if (!File.Exists(path)) continue;
            try
            {
                var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
                if ((info.ProductName ?? "").Contains("OptiScaler", StringComparison.OrdinalIgnoreCase) ||
                    (info.FileDescription ?? "").Contains("OptiScaler", StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private static bool HasUnmanagedSm86Files(string directory)
    {
        var modDir = SafePaths.Child(directory, "dlssg_sm86");
        if (!Directory.Exists(modDir)) return false;
        try
        {
            return Directory.EnumerateFiles(modDir, "*.dll", SearchOption.AllDirectories).Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool CanChangeLibraryUnlocker() => HasGame() &&
        SelectedLibraryGame?.Inventory is { } game && ExecutableFor(game) is not null;

    private static bool ConfirmAntiCheat(ScanGame game) => game.AntiCheat is not { Length: > 0 } names ||
        Confirm(GetText("Cockpit.AntiCheatDetected"), GetText("Cockpit.ChangingDLLsOrModsMayResultIn", game.Root.Title, string.Join(", ", names)));

    private bool CanInstallLibraryUnlocker() => CanChangeLibraryUnlocker() &&
        SelectedLibraryGame?.Inventory?.Dlls.Any(d => d.Kind == "FG" && !d.ModComponent && CanReplace(d)) == true;

    private Task ChangeLibraryUnlocker(bool remove, bool newerOnly = false)
    {
        var row = SelectedLibraryGame!;
        var game = row.Inventory!;
        var installed = unlocker;
        var target = InstallationFor(game);
        var exe = target.Executables[0];
        return RunAsync(async token =>
        {
            lastUnlockerError = null;
            NotifyUnlockerCard();
            try
            {
                if (!remove && !ConfirmAntiCheat(game)) return;

                if (!remove && !newerOnly)
                {
                    var fullExe = SafePaths.Child(target.Root, exe);
                    if (GameExecutableSelection.FindUnrealRuntimeForRootBootstrapper(game, fullExe) is { } betterExe &&
                        SafePaths.Contains(target.Root, betterExe))
                    {
                        var choice = ConfirmationDialog.Show(Application.Current.MainWindow,
                            GetText("Cockpit.SwitchToRenderingExecutablePrompt",
                                Path.GetFileName(fullExe),
                                Path.GetRelativePath(target.Root, betterExe)),
                            GetText("Cockpit.SwitchToRenderingExecutableTitle"),
                            MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
                        if (choice == MessageBoxResult.Cancel)
                        {
                            Status = Message("Library.Cancelled");
                            return;
                        }
                        if (choice == MessageBoxResult.Yes)
                        {
                            await SaveExecutableAsync(row, betterExe, token);
                            row = SelectedLibraryGame ?? allGames.First(g => g.Id == row.Id);
                            exe = Path.GetRelativePath(target.Root, betterExe);
                            target = new(target.Root, [exe]);
                            installed = await Task.Run(() => ManagedMods().History(target, exe).FirstOrDefault()?.Mod?.Version, token);
                        }
                    }
                }

                var exeDirectory = Path.GetDirectoryName(SafePaths.Child(target.Root, exe))!;
                var pendingForGame = await Task.Run(() => CreateTransactions().Pending()
                    .Where(j => SafePaths.Contains(j.Root, target.Root) || SafePaths.Contains(target.Root, j.Root))
                    .ToArray(), token);
                if (pendingForGame.Length > 0)
                {
                    if (!Confirm(GetText("Cockpit.PendingRollbackTitle"),
                            GetText("Cockpit.PendingRollbackPrompt", game.Root.Title)))
                    {
                        Status = Message("Library.Cancelled");
                        return;
                    }
                    Indeterminate = true;
                    Status = Message("Library.RecoveringFileTransaction");
                    await Task.Run(() =>
                    {
                        var tx = CreateTransactions();
                        foreach (var pending in pendingForGame)
                        {
                            var rollbackTarget = SamePath(pending.Root, target.Root)
                                ? target
                                : new Installation(pending.Root, [Path.GetRelativePath(pending.Root, SafePaths.Child(target.Root, exe))]);
                            tx.Rollback(rollbackTarget, pending.Id);
                        }
                    }, token);
                    await RefreshRecoveryAsync(CancellationToken.None, reportStatus: false);
                }

                var timing = new OperationTiming(remove ? "Unlocker remove" : newerOnly ? "Unlocker update" : "Unlocker install");
                var service = ManagedMods(RecommendedFrames(row.Title));

                if (!remove && (newerOnly || modPackageDirectory is null))
                {
                    Status = Message("Cockpit.CheckingForAStableUnlockerRelease");
                    Indeterminate = true;
                    await timing.MeasureAsync("download/cache", () =>
                        RunStepAsync(GetText("Cockpit.UnlockerStepDownload"), null, () => FetchUnlockerAsync(token)));
                }

                if (newerOnly && (installed?.ReleaseTag is not { } installedTag ||
                    !ModDownloadService.IsUpgrade(installedTag, modReleaseTag)))
                {
                    Toast = Status = Message("Cockpit.NoNewerStableReleaseIsAvailableFor");
                    return;
                }

                var fallbackProxy = SelectedModProxy ?? installed?.Proxy ??
                    (DllDetectionService.IsProxy(row.Proxy) ? row.Proxy : null) ??
                    (DllDetectionService.IsProxy(settings.DefaultProxy) ? settings.DefaultProxy : null) ??
                    ModPackage.DefaultProxies[0];
                var preferred = newerOnly && installed is not null
                    ? ModProxies.FirstOrDefault(p => p.Equals(installed.Proxy, StringComparison.OrdinalIgnoreCase)) ?? fallbackProxy
                    : fallbackProxy;

                string? proxy = null;
                var overwriteUnmanaged = false;
                if (!remove)
                {
                    var (optiProxyInDir, unmanagedSm86) = await Task.Run(() =>
                        (DetectOptiProxyInDirectory(target, exe, exeDirectory),
                         installed is null && HasUnmanagedSm86Files(exeDirectory)), token);
                    var preferredUsedByOpti = optiProxyInDir is not null &&
                        preferred.Equals(optiProxyInDir, StringComparison.OrdinalIgnoreCase);

                    if (unmanagedSm86 && !preferredUsedByOpti)
                    {
                        if (!Confirm(GetText("Cockpit.OverwriteUnmanagedSm86Title"),
                                GetText("Cockpit.OverwriteUnmanagedSm86Prompt", exeDirectory, modReleaseTag ?? "SM86", preferred)))
                        {
                            Status = Message("Library.Cancelled");
                            return;
                        }
                        proxy = preferred;
                        overwriteUnmanaged = true;
                    }
                    else
                    {
                        proxy = ResolveProxy(target, exe, preferred, ModProxies, installed?.Proxy, optiProxyInDir);
                        if (proxy is null) return;
                        if (unmanagedSm86)
                        {
                            if (!Confirm(GetText("Cockpit.OverwriteUnmanagedSm86Title"),
                                    GetText("Cockpit.OverwriteUnmanagedSm86Prompt", exeDirectory, modReleaseTag ?? "SM86", proxy)))
                            {
                                Status = Message("Library.Cancelled");
                                return;
                            }
                            overwriteUnmanaged = true;
                        }
                    }
                    SelectedModProxy = proxy;
                }
                else if (!Confirm(GetText("Cockpit.Remove", UnlockerName), game.Root.Title))
                {
                    return;
                }

                Indeterminate = true;
                var id = await Task.Run(() =>
                {
                    SetOperationContext(GetText("Cockpit.UnlockerStepTarget", exeDirectory), exeDirectory);
                    if (!Directory.Exists(exeDirectory))
                        throw new OperationStepException(
                            GetText("Cockpit.UnlockerStepTarget", exeDirectory),
                            exeDirectory,
                            new DirectoryNotFoundException(GetText("Cockpit.UnlockerTargetMissing", exeDirectory)));

                    if (remove)
                    {
                        SetOperationContext(GetText("Cockpit.UnlockerStepCopy", exeDirectory), exeDirectory);
                        try
                        {
                            return timing.Measure("remove", () => service.Remove(target, exe, null, token));
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            throw WrapModOperationError(ex, exeDirectory);
                        }
                    }

                    try
                    {
                        timing.Measure("precheck", () =>
                        {
                            GameScanner.RequireModifiableTargeted(target.Root, exeDirectory, token, game.AntiCheat);
                            return 0;
                        });
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        throw new OperationStepException(GetText("Cockpit.UnlockerStepTarget", target.Root), target.Root, ex);
                    }

                    var fg = game.Dlls.FirstOrDefault(d => d.Kind == "FG" && !d.ModComponent && CanReplace(d))
                        ?? throw new OperationStepException(
                            GetText("Cockpit.UnlockerStepTarget", target.Root),
                            target.Root,
                            new IOException(GetText("ModInstallationService.ANativeX64FrameGenerationDLLIs")));

                    ModPackage package;
                    SetOperationContext(GetText("Cockpit.UnlockerStepPackage"), modPackageDirectory);
                    try
                    {
                        package = timing.Measure("package", () => ModPackage.Read(modPackageDirectory!, proxy!, token));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        throw new OperationStepException(GetText("Cockpit.UnlockerStepPackage"), modPackageDirectory, ex);
                    }

                    SetOperationContext(GetText("Cockpit.UnlockerStepCopy", exeDirectory), exeDirectory);
                    try
                    {
                        return timing.Measure("install", () => service.Install(target, exe, Path.GetRelativePath(target.Root, fg.Path), package,
                            modReleaseTag ?? "SM86", modReleaseTag, newerOnly, token, overwriteUnmanaged));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        throw WrapModOperationError(ex, exeDirectory);
                    }
                }, token);

                try
                {
                    SetOperationContext(GetText("Cockpit.UnlockerStepRefresh"), target.Root);
                    await timing.MeasureAsync("refresh", () => RefreshGameInventoryTargetedAsync(game, exeDirectory));
                }
                catch (Exception refreshError) when (refreshError is IOException or UnauthorizedAccessException)
                {
                    Notes = [.. Notes, $"{GetText("Cockpit.UnlockerStepRefresh")}: {refreshError.Message}"];
                }

                RefreshModCockpit(force: true);
                timing.Log();
                Notes = [.. Notes.TakeLast(199), timing.Summary()];
                Percent = 100;
                Toast = Status = id is null ? Message("Cockpit.FilesAreAlreadyUpToDateOr") :
                    remove ? Message("Cockpit.UnlockerRemoved") : newerOnly ? Message("Cockpit.UpdatedUnlockerTo", modReleaseTag) : Message("Cockpit.UnlockerInstalled");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastUnlockerError = (target.Root, DescribeOperationFailure(ex).UserMessage);
                throw;
            }
            finally
            {
                ClearOperationContext();
                try { await RefreshRecoveryAsync(CancellationToken.None, reportStatus: false); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { }
                RefreshModCockpit(force: true);
            }
        });
    }

    private void SetOperationContext(string step, string? targetPath)
    {
        currentOperationStep = step;
        currentOperationTarget = targetPath;
    }

    private void ClearOperationContext()
    {
        currentOperationStep = null;
        currentOperationTarget = null;
    }

    private async Task RunStepAsync(string step, string? targetPath, Func<Task> action)
    {
        SetOperationContext(step, targetPath);
        try { await action(); }
        catch (Exception ex) when (ex is not OperationCanceledException && ex is not OperationStepException)
        {
            throw new OperationStepException(step, targetPath, ex);
        }
    }

    private static OperationStepException WrapModOperationError(Exception ex, string exeDirectory)
    {
        if (ex is OperationStepException already) return already;
        var iniPath = Path.Combine(exeDirectory, "dlssg_sm86.ini");
        var isIniError = ex is ArgumentException ||
            ex.Message.Contains("INI", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("dlssg_sm86.ini", StringComparison.OrdinalIgnoreCase);
        var step = isIniError
            ? GetText("Cockpit.UnlockerStepIni", iniPath)
            : GetText("Cockpit.UnlockerStepCopy", exeDirectory);
        var isPendingRollback = ex.Message.Contains(GetText("FileTransactions.ARollbackIsPendingForThisInstallation"), StringComparison.OrdinalIgnoreCase);
        var rolledBack = ex is not AggregateException && ex is not GameRunningException && !isIniError && !isPendingRollback &&
            (ex is UnauthorizedAccessException || ex is IOException);
        return new OperationStepException(step, isIniError ? iniPath : exeDirectory, ex, rolledBack);
    }

    private (string UserMessage, string TechnicalLog) DescribeOperationFailure(Exception error)
    {
        string? step = currentOperationStep;
        string? targetPath = currentOperationTarget;
        var rolledBack = false;
        var inner = error;
        if (error is OperationStepException stepEx)
        {
            step = stepEx.Step;
            targetPath = stepEx.TargetPath ?? targetPath;
            rolledBack = stepEx.RolledBack;
            inner = stepEx.InnerException ?? stepEx;
        }

        string reason;
        var pendingNote = "";
        if (inner is AggregateException aggregate)
        {
            var primary = aggregate.InnerExceptions.FirstOrDefault() ?? aggregate;
            inner = primary;
            pendingNote = GetText("Cockpit.UnlockerRollbackPending", aggregate.Message);
            rolledBack = false;
        }

        var hresult = unchecked((uint)inner.HResult);
        if (inner is GameRunningException)
        {
            reason = inner.Message;
        }
        else if (hresult is 0x800700E1u or 0x800700E0u)
        {
            reason = GetText("Cockpit.UnlockerAntivirusBlocked", targetPath ?? "—");
        }
        else if (hresult is 0x80070020u or 0x80070021u)
        {
            reason = GetText("Cockpit.UnlockerFileLocked", targetPath ?? "—");
        }
        else if (hresult is 0x80070070u or 0x80070027u)
        {
            reason = GetText("Cockpit.UnlockerDiskFull", targetPath ?? "—");
        }
        else if (inner is UnauthorizedAccessException or System.Security.SecurityException || hresult == 0x80070005u)
        {
            reason = targetPath is not null
                ? GetText("Cockpit.UnlockerAccessDenied", targetPath)
                : inner.Message;
        }
        else if (inner is HttpRequestException httpError)
        {
            var status = httpError.StatusCode is { } code ? $" (HTTP {(int)code})" : "";
            reason = GetText("Cockpit.UnlockerNetworkError", status, httpError.Message);
        }
        else
        {
            reason = inner.Message;
        }

        if (rolledBack)
            reason += GetText("Cockpit.UnlockerRollbackApplied");
        if (pendingNote.Length > 0)
            reason += pendingNote;

        var userMessage = string.IsNullOrWhiteSpace(step)
            ? GetText("Library.OperationFailed", reason)
            : GetText("Cockpit.UnlockerStepFailed", step, reason);

        var technical = $"{DateTime.Now:HH:mm:ss} · {(string.IsNullOrWhiteSpace(step) ? "Error" : step)} · " +
            $"{inner.GetType().Name} (0x{inner.HResult:X8})" +
            $"{(string.IsNullOrWhiteSpace(targetPath) ? "" : $" · {targetPath}")}: {inner.Message}";

        return (userMessage, technical);
    }

    private ModDownloadService UnlockerDownloads() => new(Http, Path.Combine(storage, "Katalog", "Unlocker"));

    private async Task LoadCachedUnlockerAsync(CancellationToken token)
    {
        try
        {
            if (await Task.Run(() => UnlockerDownloads().ReadCached(token), token) is { } release)
            {
                SelectModPackage(release.Directory, release.Proxies, release.Tag);
                NotifyCatalogSummary();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { Notes = [.. Notes, Message("Cockpit.UnlockerCatalog", e.Message)]; }
    }

    private async Task FetchUnlockerAsync(CancellationToken token)
    {
        var progress = CreateThrottledTransferProgress(token);
        var release = await UnlockerDownloads().GetLatestAsync(progress, token);
        SelectModPackage(release.Directory, release.Proxies, release.Tag);
        NotifyCatalogSummary();
        try { await EnforceCatalogCacheLimitAsync(token); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Notes = [.. Notes, Message("Catalog.CacheCleanupFailed", e.Message)]; }
    }

    private void RefreshModCockpit(bool force = false)
    {
        RefreshIniStatus();
        var game = SelectedLibraryGame?.Inventory;
        var executable = game is null ? null : ExecutableFor(game);
        var directory = executable is null ? null : Path.GetDirectoryName(executable);
        if (!force && directory == modSettingsRoot)
        {
            NotifyUnlockerCard();
            return;
        }
        modSettingsRoot = directory;
        unlocker = null;
        unlockerUpdatesPaused = false;
        optiInstalledProxy = null;
        var version = ++modCockpitVersion;
        if (game is not null && executable is not null)
        {
            var target = InstallationFor(game);
            var exe = target.Executables[0];
            var gameProxy = SelectedLibraryGame?.Proxy;
            _ = RefreshModCockpitAsync(version, target, exe, gameProxy);
        }
        NotifyUnlockerCard();
        NotifyOptiCard();
    }

    private async Task RefreshModCockpitAsync(int version, Installation target, string exe, string? gameProxy)
    {
        try
        {
            var state = await Task.Run(() =>
            {
                var revision = ManagedMods().History(target, exe).FirstOrDefault()?.Mod;
                string? optiProxyName = null;
                if (InstalledOpti(target, exe) is { } installed)
                    optiProxyName = Path.GetFileName(new OptiScalerService(CreateTransactions()).InstalledProxy(installed));
                return (Version: revision?.Version, Paused: revision?.UpdatesPaused == true, OptiProxy: optiProxyName);
            });
            if (version != modCockpitVersion) return;
            unlocker = state.Version;
            unlockerUpdatesPaused = state.Paused;
            if (unlocker?.Proxy is { } activeProxy &&
                ModProxies.FirstOrDefault(p => p.Equals(activeProxy, StringComparison.OrdinalIgnoreCase)) is { } matchingProxy)
                SelectedModProxy = matchingProxy;
            else if (gameProxy is { Length: > 0 } &&
                ModProxies.FirstOrDefault(p => p.Equals(gameProxy, StringComparison.OrdinalIgnoreCase)) is { } rowProxy)
                SelectedModProxy = rowProxy;
            optiInstalledProxy = state.OptiProxy;
            NotifyUnlockerCard();
            NotifyOptiCard();
            CommandManager.InvalidateRequerySuggested();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            if (version == modCockpitVersion)
                Notes = [.. Notes, e.Message];
        }
    }

    private void NotifyUnlockerCard()
    {
        Notify(nameof(UnlockerInstalled));
        Notify(nameof(UnlockerInstallLabel));
        Notify(nameof(UnlockerStatus));
        Notify(nameof(UnlockerHasFiles));
        Notify(nameof(UnlockerBadge));
        Notify(nameof(HasUnlockerError));
        Notify(nameof(UnlockerHint));
        Notify(nameof(HasUnlockerHint));
        Notify(nameof(UnlockerInstallToolTip));
        NotifySimpleGameState();
    }

    private sealed record ModRelease(string tag_name, ReleaseAsset[] assets);
    private sealed record ReleaseAsset(string name);

    private async Task CheckModReleasesAsync(CancellationToken token, bool reportStatus)
    {
        if (reportStatus) Status = Message("Cockpit.CheckingGitHubReleases");
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var releases = await Task.WhenAll(
                CheckModReleaseAsync("optiscaler/OptiScaler", "OptiScaler", timeout.Token),
                CheckModReleaseAsync("sdli1995/dlssg_for_sm86", "Unlocker", timeout.Token));
            token.ThrowIfCancellationRequested();
            ModUpdatesAvailable = releases.Any(r => r.Available);
            ReleaseStatus = releases[0].Label + " · " + releases[1].Label;
            if (reportStatus) Toast = Status = ReleaseStatus;
        }
    }

    private async Task<(LocalizedText Label, bool Available, string? Tag)> CheckModReleaseAsync(string repository, string label, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/releases/latest");
            request.Headers.UserAgent.ParseAdd("DLSSManager-CSharp");
            using var response = await Http.SendAsync(request, token);
            response.EnsureSuccessStatusCode();
            var release = await response.Content.ReadFromJsonAsync<ModRelease>(cancellationToken: token)
                ?? throw new IOException(GetText("Cockpit.ReleaseMissing"));
            var installed = label == "Unlocker" ? modReleaseTag : OptiPackages.FirstOrDefault()?.Source.Split(' ').LastOrDefault();
            token.ThrowIfCancellationRequested();
            var available = release.assets.Length > 0 && (label == "Unlocker"
                ? ModDownloadService.ParseStableTag(release.tag_name) is not null &&
                  (ModDownloadService.ParseStableTag(installed) is null || ModDownloadService.IsUpgrade(installed, release.tag_name))
                : DllVersionService.Parse(release.tag_name.TrimStart('v', 'V')) is { } latest &&
                  (DllVersionService.Parse(installed?.TrimStart('v', 'V')) is not { } local || latest > local));
            return ((LocalizedText)$"{label} {release.tag_name}" + (release.assets.Length == 0 ? Message("Cockpit.NoGitHubPackage") : ""), available,
                release.assets.Length > 0 ? release.tag_name : null);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or OperationCanceledException)
        { return (Message("Cockpit.CheckFailed", label), false, null); }
    }
}
