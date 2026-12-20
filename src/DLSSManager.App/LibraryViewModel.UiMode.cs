using static DLSSManager.Core.LocalizationService;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using DLSSManager.Core;

namespace DLSSManager.App;

public sealed partial class LibraryViewModel
{
    public const string ExpertUiMode = "Expert";
    public const string SimpleUiMode = "Simple";

    private sealed record SimpleErrorState(
        string GamePath,
        string Title,
        string Message,
        string TechnicalDetails,
        bool IsConflict,
        bool CanRetry);

    private readonly Dictionary<string, SimpleErrorState> simpleErrors = new(StringComparer.OrdinalIgnoreCase);
    private bool uiModeSettingsReady;
    private string? pendingUiMode;
    private int uiModeChange;
    private Func<Task>? lastSimpleAction;

    internal Task UiModeSave { get; private set; } = Task.CompletedTask;

    public static string NormalizeUiMode(string? mode) =>
        string.Equals(mode, SimpleUiMode, StringComparison.OrdinalIgnoreCase) ? SimpleUiMode : ExpertUiMode;

    public string UiMode
    {
        get => pendingUiMode ?? NormalizeUiMode(settings.UiMode);
        set
        {
            var normalized = NormalizeUiMode(value);
            if (UiMode == normalized) return;
            pendingUiMode = normalized;
            ApplyUiModeTransition(normalized);
            NotifyUiMode();
            if (uiModeSettingsReady)
                UiModeSave = SaveUiModeAsync(++uiModeChange);
        }
    }

    public bool IsSimpleMode => UiMode == SimpleUiMode;
    public bool IsExpertMode => UiMode == ExpertUiMode;

    public ICommand SetExpertMode { get; private set; } = null!;
    public ICommand SetSimpleMode { get; private set; } = null!;
    public ICommand OpenInExpertMode { get; private set; } = null!;
    public ICommand SimpleAutoOptimize { get; private set; } = null!;
    public ICommand SimpleToggleUnlocker { get; private set; } = null!;
    public ICommand SimpleToggleOptiScaler { get; private set; } = null!;
    public ICommand SimpleRetryAction { get; private set; } = null!;
    public ICommand SimpleRestoreAction { get; private set; } = null!;
    public ICommand CopySimpleErrorDetails { get; private set; } = null!;

    private void InitializeUiModeCommands()
    {
        SetExpertMode = new Command(() =>
        {
            UiMode = ExpertUiMode;
            return Task.CompletedTask;
        }, () => true);
        SetSimpleMode = new Command(() =>
        {
            UiMode = SimpleUiMode;
            return Task.CompletedTask;
        }, () => true);
        OpenInExpertMode = new Command(() =>
        {
            var hasPendingRollback = SelectedLibraryGame is { } row &&
                PendingJournals.Any(j => SamePath(j.Root, row.Path));
            UiMode = ExpertUiMode;
            SelectedTab = hasPendingRollback ? 2 : 0;
            return Task.CompletedTask;
        }, () => true);
        SimpleAutoOptimize = new Command(RunSimpleAutoOptimizeAsync, CanRunSimpleAutoOptimize);
        SimpleToggleUnlocker = new Command(RunSimpleToggleUnlockerAsync, CanRunSimpleToggleUnlocker);
        SimpleToggleOptiScaler = new Command(RunSimpleToggleOptiScalerAsync, CanRunSimpleToggleOptiScaler);
        SimpleRetryAction = new Command(RunSimpleRetryAsync, () => !IsBusy && SelectedLibraryGame is not null);
        SimpleRestoreAction = new Command(RunSimpleRestoreAsync, CanRunSimpleRestore);
        CopySimpleErrorDetails = new Command(CopySimpleErrorDetailsAsync, () => ActiveSimpleError is not null);
    }

    private void ApplyUiModeTransition(string mode)
    {
        if (mode == SimpleUiMode && SelectedTab is 1 or 2 or 3)
            SelectedTab = 0;
        CommandManager.InvalidateRequerySuggested();
    }

    private void NotifyUiMode()
    {
        Notify(nameof(UiMode));
        Notify(nameof(IsSimpleMode));
        Notify(nameof(IsExpertMode));
        NotifySimpleGameState();
    }

    private async Task SaveUiModeAsync(int change)
    {
        try
        {
            await WriteSettingsAsync(current => current);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notes = [.. Notes, e.Message];
        }
        finally
        {
            if (change == uiModeChange)
            {
                pendingUiMode = null;
                Notify(nameof(UiMode));
                Notify(nameof(IsSimpleMode));
                Notify(nameof(IsExpertMode));
            }
        }
    }

    private SimpleErrorState? ActiveSimpleError
    {
        get
        {
            if (SelectedLibraryGame is not { } row) return null;
            var key = NormalizePathKey(row.Path);
            if (simpleErrors.TryGetValue(key, out var recorded)) return recorded;

            if (PendingJournals.Any(j => SamePath(j.Root, row.Path)))
            {
                return new SimpleErrorState(
                    row.Path,
                    GetText("SimpleMode.ErrorCardTitle"),
                    GetText("SimpleMode.PendingRollbackError"),
                    $"Game: {row.Title}\nPath: {row.Path}\nIssue: Pending rollback journal",
                    IsConflict: false,
                    CanRetry: false);
            }

            if (string.IsNullOrWhiteSpace(row.Path) || !Directory.Exists(row.Path))
            {
                return new SimpleErrorState(
                    row.Path,
                    GetText("SimpleMode.ErrorCardTitle"),
                    GetText("SimpleMode.MissingFolderError"),
                    $"Game: {row.Title}\nPath: {row.Path}\nIssue: Directory not found",
                    IsConflict: false,
                    CanRetry: true);
            }

            if (row.Inventory?.AntiCheat is { Length: > 0 } antiCheat)
            {
                var names = string.Join(", ", antiCheat);
                return new SimpleErrorState(
                    row.Path,
                    GetText("SimpleMode.ConflictCardTitle"),
                    GetText("SimpleMode.SubtitleAntiCheat", names),
                    $"Game: {row.Title}\nPath: {row.Path}\nAnti-Cheat: {names}",
                    IsConflict: true,
                    CanRetry: false);
            }

            if (row.Inventory is not null && ExecutableFor(row.Inventory) is null)
            {
                return new SimpleErrorState(
                    row.Path,
                    GetText("SimpleMode.ErrorCardTitle"),
                    GetText("SimpleMode.MissingExecutableError"),
                    $"Game: {row.Title}\nPath: {row.Path}\nIssue: Executable not resolved",
                    IsConflict: false,
                    CanRetry: false);
            }

            return null;
        }
    }

    public bool HasSimpleError => ActiveSimpleError is not null;
    public bool SimpleErrorIsConflict => ActiveSimpleError?.IsConflict == true;
    public string SimpleErrorTitle => ActiveSimpleError?.Title ?? "";
    public string SimpleErrorMessage => ActiveSimpleError?.Message ?? "";
    public bool SimpleErrorCanRetry => ActiveSimpleError?.CanRetry == true;
    public bool SimpleErrorCanRestore => CanRunSimpleRestore();
    public bool HasSimpleBackup => SelectedLibraryGame?.HasBackup == true;

    public string SimpleGameStatusKind
    {
        get
        {
            if (ActiveSimpleError is { } err) return err.IsConflict ? "Warning" : "Error";
            if (SelectedLibraryGame is not { } row) return "Ready";
            if (row.UpdateAvailable) return "Update";
            if (row.Modified) return "Active";
            return "Ready";
        }
    }

    public string SimpleGameStatusText => SimpleGameStatusKind switch
    {
        "Error" => GetText("SimpleMode.StatusError"),
        "Warning" => GetText("SimpleMode.StatusProtected"),
        "Update" => GetText("SimpleMode.StatusUpdateAvailable"),
        "Active" => GetText("SimpleMode.StatusActive"),
        _ => GetText("SimpleMode.StatusReady")
    };

    public string SimpleGameSubtitle
    {
        get
        {
            if (SelectedLibraryGame is not { } row) return "";
            if (row.Inventory?.AntiCheat is { Length: > 0 } names)
                return GetText("SimpleMode.SubtitleAntiCheat", string.Join(", ", names));
            if (row.UpdateAvailable) return GetText("SimpleMode.SubtitleUpdate");
            if (row.Modified) return GetText("SimpleMode.SubtitleActive");
            if (row.Inventory is null) return GetText("SimpleMode.SubtitlePendingScan");
            return GetText("SimpleMode.SubtitleReady");
        }
    }

    public string SimpleAutoActionLabel =>
        (ActiveSimpleError is { CanRetry: true } || SelectedLibraryGame?.UpdateAvailable == true)
            ? GetText("SimpleMode.ApplyFix")
            : GetText("SimpleMode.AutoOptimize");

    public string SimpleUpscalingSummary
    {
        get
        {
            if (SelectedLibraryGame is not { } row) return "—";
            if (row.Inventory is null) return GetText("SimpleMode.UpscalingNotScanned");
            if (row.UpdateAvailable) return GetText("SimpleMode.UpscalingUpdateReady");
            if (row.HasDlss || row.Modified) return GetText("SimpleMode.UpscalingUpToDate");
            return GetText("SimpleMode.UpscalingStandard");
        }
    }

    public string SimpleBackupSummary =>
        SelectedLibraryGame?.HasBackup == true
            ? GetText("SimpleMode.BackupActive")
            : GetText("SimpleMode.BackupAutomatic");

    public string SimpleAutomationSummary =>
        SelectedLibraryGame?.Inventory?.AntiCheat is { Length: > 0 }
            ? GetText("SimpleMode.AutomationProtected")
            : GetText("SimpleMode.AutomationActive");

    public string SimpleUnlockerStatusKind
    {
        get
        {
            if (SelectedLibraryGame is not { } row) return "Muted";
            if (row.Inventory?.AntiCheat is { Length: > 0 }) return "Warning";
            if (UnlockerInstalled) return "Active";
            if (row.Inventory is null) return "Ready";
            return row.Inventory.Dlls.Any(d => d.Kind == "FG" && !d.ModComponent && CanReplace(d)) ? "Ready" : "Muted";
        }
    }

    public string SimpleUnlockerStatusText => SimpleUnlockerStatusKind switch
    {
        "Active" => GetText("SimpleMode.StatusActive"),
        "Warning" => GetText("SimpleMode.StatusProtected"),
        "Muted" => GetText("SimpleMode.ModNoNativeFg"),
        _ => SelectedLibraryGame?.Inventory is null
            ? GetText("SimpleMode.UpscalingNotScanned")
            : GetText("SimpleMode.ModAvailable")
    };

    public string SimpleUnlockerActionLabel =>
        UnlockerInstalled ? GetText("SimpleMode.Disable") : GetText("SimpleMode.Enable");

    public string SimpleOptiStatusKind
    {
        get
        {
            if (SelectedLibraryGame is not { } row) return "Muted";
            if (row.Inventory?.AntiCheat is { Length: > 0 }) return "Warning";
            if (OptiInstalled) return "Active";
            return "Ready";
        }
    }

    public string SimpleOptiStatusText => SimpleOptiStatusKind switch
    {
        "Active" => GetText("SimpleMode.StatusActive"),
        "Warning" => GetText("SimpleMode.StatusProtected"),
        _ => SelectedLibraryGame?.Inventory is null
            ? GetText("SimpleMode.UpscalingNotScanned")
            : GetText("SimpleMode.ModAvailable")
    };

    public string SimpleOptiActionLabel =>
        OptiInstalled ? GetText("SimpleMode.Disable") : GetText("SimpleMode.Enable");

    private void NotifySimpleGameState()
    {
        Notify(nameof(HasSimpleError));
        Notify(nameof(SimpleErrorIsConflict));
        Notify(nameof(SimpleErrorTitle));
        Notify(nameof(SimpleErrorMessage));
        Notify(nameof(SimpleErrorCanRetry));
        Notify(nameof(SimpleErrorCanRestore));
        Notify(nameof(HasSimpleBackup));
        Notify(nameof(SimpleGameStatusKind));
        Notify(nameof(SimpleGameStatusText));
        Notify(nameof(SimpleGameSubtitle));
        Notify(nameof(SimpleAutoActionLabel));
        Notify(nameof(SimpleUpscalingSummary));
        Notify(nameof(SimpleBackupSummary));
        Notify(nameof(SimpleAutomationSummary));
        Notify(nameof(SimpleUnlockerStatusKind));
        Notify(nameof(SimpleUnlockerStatusText));
        Notify(nameof(SimpleUnlockerActionLabel));
        Notify(nameof(SimpleOptiStatusKind));
        Notify(nameof(SimpleOptiStatusText));
        Notify(nameof(SimpleOptiActionLabel));
        CommandManager.InvalidateRequerySuggested();
    }

    internal void RecordSimpleErrorForSelectedGame(string userMessage, string technicalLog)
    {
        if (SelectedLibraryGame is not { } row) return;
        simpleErrors[NormalizePathKey(row.Path)] = new SimpleErrorState(
            row.Path,
            GetText("SimpleMode.ErrorCardTitle"),
            userMessage,
            $"Game: {row.Title}\nPath: {row.Path}\n{technicalLog}",
            IsConflict: false,
            CanRetry: true);
        NotifySimpleGameState();
    }

    private void ClearSimpleErrorForGame(string path)
    {
        if (simpleErrors.Remove(NormalizePathKey(path)))
            NotifySimpleGameState();
    }

    private bool CanRunSimpleAutoOptimize() =>
        !IsBusy && SelectedLibraryGame is { } row &&
        row.Inventory?.AntiCheat is not { Length: > 0 };

    private bool CanRunSimpleToggleUnlocker()
    {
        if (IsBusy || SelectedLibraryGame is not { } row) return false;
        if (UnlockerInstalled) return true;
        if (row.Inventory?.AntiCheat is { Length: > 0 }) return false;
        return row.Inventory is null ||
               row.Inventory.Dlls.Any(d => d.Kind == "FG" && !d.ModComponent && CanReplace(d));
    }

    private bool CanRunSimpleToggleOptiScaler()
    {
        if (IsBusy || SelectedLibraryGame is not { } row) return false;
        if (OptiInstalled) return true;
        if (row.Inventory?.AntiCheat is { Length: > 0 }) return false;
        return row.Inventory is null || !row.Inventory.OptiScalerPresent || optiInstalledProxy is not null;
    }

    private async Task EnsureSimpleGameReadyForModAsync()
    {
        if (SelectedLibraryGame is not { } row) return;
        if (row.Inventory is not null && ExecutableFor(row.Inventory) is not null) return;
        await RunAsync(async token =>
        {
            if (string.IsNullOrWhiteSpace(row.Path) || !Directory.Exists(row.Path))
                throw new DirectoryNotFoundException(GetText("SimpleMode.MissingFolderError"));
            if (row.Inventory is null)
            {
                Status = Message("SimpleMode.ScanningGame", row.Title);
                Indeterminate = true;
                var scanned = await Task.Run(() =>
                {
                    var exe = Path.IsPathFullyQualified(row.Executable)
                        ? Path.GetRelativePath(row.Path, row.Executable) : null;
                    if (exe is not null && (Path.IsPathRooted(exe) || exe.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                        exe = null;
                    var scanResult = new GameScanner(Path.Combine(storage, "cache"))
                        .Scan(new([new ScanRoot(row.Title, row.Path, row.Launcher, exe)], [], []), token: token);
                    return GameTitleResolver.ResolveBatch(scanResult.Games, nvidiaProfileBatchLookup: NvidiaProfiles.ResolveProfileNames)
                        .FirstOrDefault();
                }, token);
                if (scanned is not null)
                {
                    await RememberInventoriesAsync([scanned]);
                    RefreshModCockpit(force: true);
                }
                row = SelectedLibraryGame ?? allGames.FirstOrDefault(g => g.Id == row.Id) ?? row;
            }
            if (row.Inventory is { } inv && ExecutableFor(inv) is null &&
                GameExecutableSelection.FromScan(inv) is { } detected)
            {
                await SaveGamesAsync(allGames.Select(g => g.Id == row.Id ? g with { Executable = detected } : g).ToArray(), token);
            }
            Percent = 100;
        });
    }

    private async Task RunSimpleToggleUnlockerAsync()
    {
        lastSimpleAction = RunSimpleToggleUnlockerAsync;
        if (SelectedLibraryGame is not { } row) return;
        ClearSimpleErrorForGame(row.Path);
        if (UnlockerInstalled)
        {
            await ChangeLibraryUnlocker(remove: true);
            NotifySimpleGameState();
            return;
        }
        await EnsureSimpleGameReadyForModAsync();
        if (SelectedLibraryGame is not { Inventory: { } inv } updated) return;
        if (inv.AntiCheat is { Length: > 0 })
        {
            NotifySimpleGameState();
            return;
        }
        if (ExecutableFor(inv) is null)
        {
            RecordSimpleErrorForSelectedGame(GetText("SimpleMode.MissingExecutableError"), "Executable not resolved");
            return;
        }
        if (!inv.Dlls.Any(d => d.Kind == "FG" && !d.ModComponent && CanReplace(d)))
        {
            var hint = GetText("Cockpit.UnlockerHintNoNativeFg");
            SetTimedToast(hint, "Warning", seconds: 6);
            NotifySimpleGameState();
            return;
        }
        await ChangeLibraryUnlocker(remove: false);
        NotifySimpleGameState();
    }

    private async Task RunSimpleToggleOptiScalerAsync()
    {
        lastSimpleAction = RunSimpleToggleOptiScalerAsync;
        if (SelectedLibraryGame is not { } row) return;
        ClearSimpleErrorForGame(row.Path);
        if (OptiInstalled)
        {
            await RunAsync(t => ChangeOptiAsync(true, t));
            NotifySimpleGameState();
            return;
        }
        await EnsureSimpleGameReadyForModAsync();
        if (SelectedLibraryGame is not { Inventory: { } inv }) return;
        if (inv.AntiCheat is { Length: > 0 })
        {
            NotifySimpleGameState();
            return;
        }
        if (ExecutableFor(inv) is null)
        {
            RecordSimpleErrorForSelectedGame(GetText("SimpleMode.MissingExecutableError"), "Executable not resolved");
            return;
        }
        await RunAsync(t => ChangeOptiAsync(false, t));
        NotifySimpleGameState();
    }

    private bool CanRunSimpleRestore() =>
        !IsBusy && SelectedLibraryGame is { } row &&
        (row.HasBackup || PendingJournals.Any(j => SamePath(j.Root, row.Path)));

    private Task RunSimpleAutoOptimizeAsync()
    {
        lastSimpleAction = RunSimpleAutoOptimizeAsync;
        return RunAsync(SimpleAutoOptimizeCoreAsync);
    }

    private Task RunSimpleRetryAsync()
    {
        if (SelectedLibraryGame is { } row)
            ClearSimpleErrorForGame(row.Path);
        return (lastSimpleAction ?? RunSimpleAutoOptimizeAsync)();
    }

    private Task RunSimpleRestoreAsync()
    {
        if (SelectedLibraryGame is not { } row) return Task.CompletedTask;
        var pending = PendingJournals.FirstOrDefault(j => SamePath(j.Root, row.Path));
        if (pending is not null)
        {
            return RunAsync(async token =>
            {
                Indeterminate = true;
                Status = Message("Library.RecoveringFileTransaction");
                var executable = row.Inventory is { } inv ? ExecutableFor(inv) : null;
                if (string.IsNullOrWhiteSpace(executable) && Path.IsPathFullyQualified(row.Executable) && File.Exists(row.Executable))
                    executable = row.Executable;
                if (string.IsNullOrWhiteSpace(executable))
                    throw new IOException(GetText("SimpleMode.MissingExecutableError"));
                var installation = new Installation(pending.Root, [Path.GetRelativePath(pending.Root, executable)]);
                await Task.Run(() => CreateTransactions().Rollback(installation, pending.Id), token);
                await RefreshRecoveryAsync(CancellationToken.None, reportStatus: false);
                ClearSimpleErrorForGame(row.Path);
                RefreshInspector();
                Percent = 100;
                Toast = Status = Message("Library.FileTransactionRecovered");
            });
        }
        var backups = Backups.Where(b => SamePath(b.Game.Root.Path, row.Path)).ToArray();
        if (backups.Length == 0) return Task.CompletedTask;
        ClearSimpleErrorForGame(row.Path);
        return ExecuteRestore(backups);
    }

    private Task CopySimpleErrorDetailsAsync()
    {
        if (ActiveSimpleError is not { } error) return Task.CompletedTask;
        try
        {
            Clipboard.SetText(error.TechnicalDetails);
            SetTimedToast(Message("SimpleMode.DetailsCopied"), "Success", seconds: 4);
        }
        catch (ExternalException e)
        {
            SetTimedToast(Message("SimpleMode.CouldNotCopyDetails", e.Message), "Warning", seconds: 5);
        }
        return Task.CompletedTask;
    }

    private async Task SimpleAutoOptimizeCoreAsync(CancellationToken token)
    {
        if (SelectedLibraryGame is not { } row) return;
        ClearSimpleErrorForGame(row.Path);

        if (string.IsNullOrWhiteSpace(row.Path) || !Directory.Exists(row.Path))
            throw new DirectoryNotFoundException(GetText("SimpleMode.MissingFolderError"));

        // 1. Targeted scan only if inventory is missing
        if (row.Inventory is null)
        {
            Status = Message("SimpleMode.ScanningGame", row.Title);
            Indeterminate = true;
            var scanned = await Task.Run(() =>
            {
                var exe = Path.IsPathFullyQualified(row.Executable)
                    ? Path.GetRelativePath(row.Path, row.Executable) : null;
                if (exe is not null && (Path.IsPathRooted(exe) || exe.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                    exe = null;
                var scanResult = new GameScanner(Path.Combine(storage, "cache"))
                    .Scan(new([new ScanRoot(row.Title, row.Path, row.Launcher, exe)], [], []), token: token);
                return GameTitleResolver.ResolveBatch(scanResult.Games, nvidiaProfileBatchLookup: NvidiaProfiles.ResolveProfileNames)
                    .FirstOrDefault();
            }, token);
            if (scanned is not null)
            {
                await RememberInventoriesAsync([scanned]);
                RefreshModCockpit(force: true);
            }
            row = SelectedLibraryGame ?? allGames.FirstOrDefault(g => g.Id == row.Id) ?? row;
        }

        var game = row.Inventory;
        if (game is null)
            throw new IOException(GetText("SimpleMode.MissingFolderError"));

        if (game.AntiCheat is { Length: > 0 } antiCheat)
        {
            NotifySimpleGameState();
            SetTimedToast(Message("SimpleMode.SubtitleAntiCheat", string.Join(", ", antiCheat)), "Warning", seconds: 7,
                actionLabel: Message("SimpleMode.OpenInExpert"),
                action: () =>
                {
                    UiMode = ExpertUiMode;
                    return Task.CompletedTask;
                });
            return;
        }

        if (ExecutableFor(game) is null)
        {
            if (GameExecutableSelection.FromScan(game) is { } detected)
            {
                await SaveGamesAsync(allGames.Select(g => g.Id == row.Id ? g with { Executable = detected } : g).ToArray(), token);
                row = SelectedLibraryGame ?? row with { Executable = detected };
            }
            if (ExecutableFor(game) is null)
                throw new IOException(GetText("SimpleMode.MissingExecutableError"));
        }

        // 2. Ensure catalog is available
        if (CatalogEntries.Length == 0)
            await RefreshAndCacheCatalogAsync(token);

        var appliedCount = 0;

        // 3. Apply recommended DLL updates with automatic backup
        var updates = UpdateCandidates(game).ToArray();
        if (updates.Length > 0)
        {
            await ApplyUpdatesAsync(game, updates, token);
            appliedCount += updates.Length;
            row = SelectedLibraryGame ?? allGames.FirstOrDefault(g => g.Id == row.Id) ?? row;
        }

        // 4. Update already-installed managed mods for this game automatically
        var modResult = new AutoUpdateResult();
        if (row.HasUnlocker)
            await TryAutoUpdateAsync("SM86", modResult, token, () => UpdateManagedModsAsync(IniMod.Sm86, [row], modResult, token));
        if (row.HasOptiScaler)
            await TryAutoUpdateAsync("OptiScaler", modResult, token, () => UpdateManagedModsAsync(IniMod.OptiScaler, [row], modResult, token));
        appliedCount += modResult.Updated;
        if (modResult.Errors.Count > 0)
            Notes = [.. Notes, .. modResult.Errors];

        // 5. Apply recommended DLSSdb frame presets if available
        if (rtx is not null)
            await ApplyDatabaseFramesAsync(token);

        // 6. Apply recommended NVIDIA DRS DLSS 4 Transformer preset (Latest / Preset K) on RTX GPUs
        var advice = HardwareAdvisorService.Evaluate(detectedGeForce?.Name ?? gpuDisplayName, detectedGeForce?.Version, game);
        if (advice.RecommendedDrsPreset is { } recommendedPreset)
        {
            var hasSr = game.Dlls.Any(d => !d.ModComponent && d.Kind == "SR");
            var hasRr = game.Dlls.Any(d => !d.ModComponent && d.Kind == "RR");
            if ((hasSr || hasRr) && row.Executable.Length > 0)
            {
                try
                {
                    var exePath = ProfileExecutable(row);
                    var currentDrs = await Task.Run(() => NvidiaProfiles.ReadDlssOverrides(exePath), token);
                    if (currentDrs is not null)
                    {
                        var targetSr = hasSr && currentDrs.SrPreset == 0 ? recommendedPreset : currentDrs.SrPreset;
                        var targetRr = hasRr && currentDrs.RrPreset == 0 ? recommendedPreset : currentDrs.RrPreset;
                        if (targetSr != currentDrs.SrPreset || targetRr != currentDrs.RrPreset)
                        {
                            var updatedDrs = currentDrs with { SrPreset = targetSr, RrPreset = targetRr };
                            await Task.Run(() => NvidiaProfiles.WriteDlssOverrides(exePath, updatedDrs), token);
                            appliedCount++;
                            var parts = new List<string>();
                            if (targetSr != currentDrs.SrPreset) parts.Add("SR: Latest/Transformer");
                            if (targetRr != currentDrs.RrPreset) parts.Add("RR: Latest/Transformer");
                            RecordGameHistory(row.Path, "DRS", GetText("History.DrsOverridesSaved"),
                                $"Auto-Optimize ({string.Join(", ", parts)})");
                        }
                    }
                }
                catch (IOException e)
                {
                    // Gracefully skip if NVAPI/Admin/profile is unavailable so Auto-Optimize still succeeds.
                    Notes = [.. Notes, $"Auto-Optimize DRS: {e.Message}"];
                }
            }
        }

        RefreshModCockpit(force: true);
        RefreshInspector();
        NotifySimpleGameState();
        Percent = 100;

        if (modResult.Errors.Count > 0 && appliedCount == 0)
        {
            var errText = string.Join(" · ", modResult.Errors.Select(e => e.Text));
            RecordSimpleErrorForSelectedGame(errText, errText);
            SetTimedToast(Message("SimpleMode.ErrorCardTitle") + ": " + errText, "Warning", seconds: 9,
                actionLabel: Message("SimpleMode.OpenInExpert"),
                action: () =>
                {
                    UiMode = ExpertUiMode;
                    return Task.CompletedTask;
                });
            return;
        }

        Toast = Status = appliedCount == 0
            ? Message("SimpleMode.AlreadyOptimal", row.Title)
            : Message("SimpleMode.OptimizeComplete", row.Title, appliedCount);
    }
}
