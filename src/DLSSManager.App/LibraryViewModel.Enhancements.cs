using static DLSSManager.Core.LocalizationService;
using System.IO;
using System.Windows.Input;
using DLSSManager.Core;
using Microsoft.Win32;

namespace DLSSManager.App;

public sealed record HistoryDisplayItem(
    string TimestampText,
    string Category,
    string Action,
    string Detail)
{
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
}

public sealed partial class LibraryViewModel
{
    private readonly Dictionary<string, PatchedDllNotice[]> patchedByGame = new(StringComparer.OrdinalIgnoreCase);
    private HardwareRecommendation? currentHardwareAdvice;
    private HistoryDisplayItem[] selectedGameHistory = [];

    private PresetChoice? selectedDrsSrQuality;
    private PresetChoice? selectedDrsRrPreset;
    private PresetChoice? selectedDrsMfgCount;

    private PatchGuardService PatchGuard => new(storage);
    private GameHistoryService GameHistory => new(storage);

    public PresetChoice[] DrsSrQualityOptions { get; } =
    [
        new("Drs.OptionDefault", 0),
        new("Drs.QualityPerformance", 1),
        new("Drs.QualityBalanced", 2),
        new("Drs.QualityQuality", 3),
        new("Drs.QualityDlaa", 4),
        new("Drs.QualityUltraPerformance", 5)
    ];

    public PresetChoice[] DrsRrPresetOptions { get; } =
    [
        new("Drs.OptionDefault", 0),
        new("Drs.RrPresetD", 4),
        new("Drs.RrPresetE", 5),
        new("Workspace.LatestDriverPreset", 0x00ffffff)
    ];

    public PresetChoice[] DrsMfgCountOptions { get; } =
    [
        new("Drs.OptionDefault", 0),
        new("Drs.Mfg2x", 1),
        new("Drs.Mfg3x", 2),
        new("Drs.Mfg4x", 3)
    ];

    public PresetChoice? SelectedDrsSrQuality
    {
        get => selectedDrsSrQuality ?? DrsSrQualityOptions[0];
        set { if (selectedDrsSrQuality == value) return; Set(ref selectedDrsSrQuality, value); CommandManager.InvalidateRequerySuggested(); }
    }

    public PresetChoice? SelectedDrsRrPreset
    {
        get => selectedDrsRrPreset ?? DrsRrPresetOptions[0];
        set { if (selectedDrsRrPreset == value) return; Set(ref selectedDrsRrPreset, value); CommandManager.InvalidateRequerySuggested(); }
    }

    public PresetChoice? SelectedDrsMfgCount
    {
        get => selectedDrsMfgCount ?? DrsMfgCountOptions[0];
        set { if (selectedDrsMfgCount == value) return; Set(ref selectedDrsMfgCount, value); CommandManager.InvalidateRequerySuggested(); }
    }

    // Patch Guard properties
    public int PatchedGameCount => patchedByGame.Count;
    public bool HasAnyPatchedGames => patchedByGame.Count > 0;
    public string AllPatchedGamesSummary => GetText("PatchGuard.AllPatchedSummary", PatchedGameCount);
    public PatchedDllNotice[] SelectedGamePatchedDlls =>
        SelectedLibraryGame is { } row && patchedByGame.TryGetValue(NormalizePathKey(row.Path), out var list)
            ? list : [];
    public bool HasSelectedGamePatch => SelectedGamePatchedDlls.Length > 0;
    public string SelectedGamePatchSummary => SelectedGamePatchedDlls is { Length: > 0 } list
        ? GetText("PatchGuard.DetectedSummary",
            list.Length,
            string.Join(", ", list.Select(n => $"{n.Tracked.Kind} ({n.Tracked.AppliedVersion})").Distinct()))
        : "";

    // Hardware Advisor properties
    public string HardwareAdviceText => currentHardwareAdvice is { } advice
        ? GetText(advice.SummaryKey, advice.SummaryArgs) : "";
    public bool HasHardwareAdvice => currentHardwareAdvice is { Tier: not GpuTier.Unknown };
    public string HardwareDriverWarning => currentHardwareAdvice is { DriverWarningKey: { } key } advice
        ? GetText(key, advice.DriverWarningArgs) : "";
    public bool HasHardwareDriverWarning => !string.IsNullOrEmpty(HardwareDriverWarning);

    // Game History (Timeline) properties
    public HistoryDisplayItem[] SelectedGameHistory
    {
        get => selectedGameHistory;
        private set
        {
            Set(ref selectedGameHistory, value);
            Notify(nameof(HasSelectedGameHistory));
            Notify(nameof(HasNoSelectedGameHistory));
            Notify(nameof(SelectedGameHistoryCount));
        }
    }
    public bool HasSelectedGameHistory => selectedGameHistory.Length > 0;
    public bool HasNoSelectedGameHistory => selectedGameHistory.Length == 0;
    public string SelectedGameHistoryCount => selectedGameHistory.Length.ToString();

    // Commands
    public ICommand ReapplyAfterPatch { get; private set; } = null!;
    public ICommand ReapplyAllPatchedGames { get; private set; } = null!;
    public ICommand DismissPatchNotice { get; private set; } = null!;
    public ICommand SaveAllDrsOverrides { get; private set; } = null!;
    public ICommand ApplyRecommendedDrs { get; private set; } = null!;
    public ICommand ResetAllDrsOverrides { get; private set; } = null!;
    public ICommand ExportGameProfile { get; private set; } = null!;
    public ICommand ImportGameProfile { get; private set; } = null!;
    public ICommand ClearGameHistory { get; private set; } = null!;

    private void InitializeEnhancementCommands()
    {
        selectedDrsSrQuality = DrsSrQualityOptions[0];
        selectedDrsRrPreset = DrsRrPresetOptions[0];
        selectedDrsMfgCount = DrsMfgCountOptions[0];

        ReapplyAfterPatch = new Command(() => RunAsync(ReapplyAfterPatchAsync),
            () => !IsBusy && HasSelectedGamePatch && SelectedLibraryGame?.Inventory is not null);
        ReapplyAllPatchedGames = new Command(() => RunAsync(ReapplyAllPatchedGamesAsync),
            () => !IsBusy && HasAnyPatchedGames);
        DismissPatchNotice = new Command(DismissSelectedPatchNoticeAsync, () => !IsBusy && HasSelectedGamePatch);
        SaveAllDrsOverrides = new Command(() => RunAsync(SaveAllDrsOverridesAsync), CanUseNvidiaProfile);
        ApplyRecommendedDrs = new Command(() => RunAsync(ApplyRecommendedDrsAsync),
            () => CanUseNvidiaProfile() && currentHardwareAdvice?.RecommendedDrsPreset is not null);
        ResetAllDrsOverrides = new Command(() => RunAsync(ResetAllDrsOverridesAsync), CanUseNvidiaProfile);
        ExportGameProfile = new Command(() => RunAsync(ExportGameProfileAsync), HasGame);
        ImportGameProfile = new Command(() => RunAsync(ImportGameProfileAsync), HasGame);
        ClearGameHistory = new Command(ClearSelectedGameHistoryAsync, () => !IsBusy && HasSelectedGameHistory);
    }

    private void RecordGameHistory(string gamePath, string category, string action, string? detail = null)
    {
        try
        {
            GameHistory.Record(gamePath, category, action, detail);
            if (SelectedLibraryGame is { } row && SamePath(row.Path, gamePath))
                RefreshSelectedGameHistory();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Non-critical diagnostic log; do not disrupt primary operation.
        }
    }

    private void RefreshPatchGuardForScannedGames(IEnumerable<ScanGame> scanned)
    {
        var guard = PatchGuard;
        var newlyPatched = 0;
        foreach (var game in scanned)
        {
            var key = NormalizePathKey(game.Root.Path);
            var notices = guard.DetectPatchedDlls(game);
            if (notices.Length > 0)
            {
                if (!patchedByGame.ContainsKey(key)) newlyPatched++;
                patchedByGame[key] = notices;
                driftedGames.Add(game.Root.Path);
            }
            else
            {
                patchedByGame.Remove(key);
                driftedGames.Remove(game.Root.Path);
            }
        }
        NotifyPatchGuard();
        if (newlyPatched > 0 && HasAnyPatchedGames)
        {
            SetTimedToast(
                Message("PatchGuard.AllPatchedSummary", PatchedGameCount),
                "Warning",
                seconds: 10,
                actionLabel: Message("PatchGuard.ReapplyAllButton"),
                action: () => RunAsync(ReapplyAllPatchedGamesAsync));
        }
    }

    private void NotifyPatchGuard()
    {
        Notify(nameof(PatchedGameCount));
        Notify(nameof(HasAnyPatchedGames));
        Notify(nameof(AllPatchedGamesSummary));
        Notify(nameof(SelectedGamePatchedDlls));
        Notify(nameof(HasSelectedGamePatch));
        Notify(nameof(SelectedGamePatchSummary));
        Notify(nameof(HasUpdateDrift));
        Notify(nameof(LibraryHealth));
        CommandManager.InvalidateRequerySuggested();
    }

    private void RefreshHardwareAdvice()
    {
        var gpuName = detectedGeForce?.Name ?? gpuDisplayName;
        currentHardwareAdvice = HardwareAdvisorService.Evaluate(
            gpuName,
            detectedGeForce?.Version,
            SelectedLibraryGame?.Inventory);
        Notify(nameof(HardwareAdviceText));
        Notify(nameof(HasHardwareAdvice));
        Notify(nameof(HardwareDriverWarning));
        Notify(nameof(HasHardwareDriverWarning));
    }

    private void RefreshSelectedGameHistory()
    {
        if (SelectedLibraryGame is not { } row)
        {
            SelectedGameHistory = [];
            return;
        }
        var items = GameHistory.GetHistory(row.Path)
            .Select(e => new HistoryDisplayItem(
                e.TimestampUtc.ToLocalTime().ToString("g", Culture),
                e.Category,
                e.Action,
                e.Detail ?? ""))
            .ToArray();
        SelectedGameHistory = items;
    }

    private void RefreshEnhancementsForSelectedGame()
    {
        RefreshHardwareAdvice();
        RefreshSelectedGameHistory();
        NotifyPatchGuard();
    }

    private Task DismissSelectedPatchNoticeAsync()
    {
        if (SelectedLibraryGame is not { } row) return Task.CompletedTask;
        PatchGuard.RemoveGame(row.Path);
        patchedByGame.Remove(NormalizePathKey(row.Path));
        driftedGames.Remove(row.Path);
        NotifyPatchGuard();
        return Task.CompletedTask;
    }

    private Task ClearSelectedGameHistoryAsync()
    {
        if (SelectedLibraryGame is not { } row) return Task.CompletedTask;
        GameHistory.ClearHistory(row.Path);
        RefreshSelectedGameHistory();
        return Task.CompletedTask;
    }

    private async Task ReapplyAfterPatchAsync(CancellationToken token)
    {
        if (SelectedLibraryGame is not { Inventory: { } game } row) return;
        var notices = SelectedGamePatchedDlls;
        if (notices.Length == 0) return;

        if (CatalogEntries.Length == 0)
            await RefreshAndCacheCatalogAsync(token);

        var updates = new List<(DllFinding Dll, DllCatalogEntry Target)>();
        var refreshedBackups = 0;
        foreach (var notice in notices)
        {
            var dll = game.Dlls.FirstOrDefault(d => SamePath(d.Path, notice.FullDllPath));
            if (dll is null || !CanReplace(dll)) continue;

            // Find exact previously applied version in catalog, or fall back to newest of same kind
            var target = CatalogEntries.FirstOrDefault(e =>
                    e.Kind.Equals(notice.Tracked.Kind, StringComparison.OrdinalIgnoreCase) &&
                    e.Version.ToString().Equals(notice.Tracked.AppliedVersion, StringComparison.OrdinalIgnoreCase))
                ?? CatalogEntries.FirstOrDefault(e =>
                    e.Kind.Equals(notice.Tracked.Kind, StringComparison.OrdinalIgnoreCase));

            if (target is null) continue;

            if (await Task.Run(() => PatchGuardService.RefreshBackupToPatchedOriginal(dll.Path), token))
                refreshedBackups++;
            updates.Add((dll, target));
        }

        if (updates.Count == 0)
        {
            Toast = Status = Message("PatchGuard.NoCatalogMatch");
            return;
        }

        await ApplyUpdatesAsync(game, [.. updates], token, game.AntiCheat);
        patchedByGame.Remove(NormalizePathKey(row.Path));
        driftedGames.Remove(row.Path);
        RecordGameHistory(row.Path, "Patch", GetText("History.PatchReapplied", updates.Count),
            string.Join(", ", updates.Select(u => $"{u.Target.Kind} {u.Target.Version}")));
        NotifyPatchGuard();
        Toast = Status = Message("PatchGuard.ReappliedSuccess", updates.Count, refreshedBackups);
    }

    private async Task ReapplyAllPatchedGamesAsync(CancellationToken token)
    {
        var snapshot = patchedByGame.ToArray();
        if (snapshot.Length == 0) return;

        if (CatalogEntries.Length == 0)
            await RefreshAndCacheCatalogAsync(token);

        var appliedGames = 0;
        var appliedDlls = 0;
        var skippedGames = 0;

        for (var i = 0; i < snapshot.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var (key, notices) = snapshot[i];
            Percent = 100d * i / snapshot.Length;

            if (!inventories.TryGetValue(key, out var game))
            {
                skippedGames++;
                continue;
            }
            if (game.AntiCheat is { Length: > 0 })
            {
                skippedGames++;
                continue;
            }

            var updates = new List<(DllFinding Dll, DllCatalogEntry Target)>();
            foreach (var notice in notices)
            {
                var dll = game.Dlls.FirstOrDefault(d => SamePath(d.Path, notice.FullDllPath));
                if (dll is null || !CanReplace(dll)) continue;

                var target = CatalogEntries.FirstOrDefault(e =>
                        e.Kind.Equals(notice.Tracked.Kind, StringComparison.OrdinalIgnoreCase) &&
                        e.Version.ToString().Equals(notice.Tracked.AppliedVersion, StringComparison.OrdinalIgnoreCase))
                    ?? CatalogEntries.FirstOrDefault(e =>
                        e.Kind.Equals(notice.Tracked.Kind, StringComparison.OrdinalIgnoreCase));
                if (target is null) continue;

                await Task.Run(() => PatchGuardService.RefreshBackupToPatchedOriginal(dll.Path), token);
                updates.Add((dll, target));
            }

            if (updates.Count == 0)
            {
                skippedGames++;
                continue;
            }

            try
            {
                await ApplyUpdatesAsync(game, [.. updates], token);
                patchedByGame.Remove(key);
                driftedGames.Remove(game.Root.Path);
                RecordGameHistory(game.Root.Path, "Patch", GetText("History.PatchReapplied", updates.Count),
                    string.Join(", ", updates.Select(u => $"{u.Target.Kind} {u.Target.Version}")));
                appliedGames++;
                appliedDlls += updates.Count;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Notes = [.. Notes, $"{game.Root.Title}: {e.Message}"];
                skippedGames++;
            }
        }

        Percent = 100;
        NotifyPatchGuard();
        RefreshInspector();
        Toast = Status = skippedGames > 0
            ? Message("PatchGuard.ReappliedAllPartial", appliedGames, appliedDlls, skippedGames)
            : Message("PatchGuard.ReappliedAllSuccess", appliedGames, appliedDlls);
    }

    private async Task ReadAllDrsOverridesAsync(CancellationToken token)
    {
        var game = SelectedLibraryGame!;
        var overrides = await Task.Run(() => NvidiaProfiles.ReadDlssOverrides(ProfileExecutable(game)), token);
        if (SelectedLibraryGame?.Id != game.Id) return;

        if (overrides is null)
        {
            GamePreset = Presets[0];
            SelectedDrsSrQuality = DrsSrQualityOptions[0];
            SelectedDrsRrPreset = DrsRrPresetOptions[0];
            SelectedDrsMfgCount = DrsMfgCountOptions[0];
            PresetStatus = Message("Workspace.NoNVIDIAProfileWasFoundForThis");
            return;
        }

        GamePreset = Presets.FirstOrDefault(p => p.Value == overrides.SrPreset) ?? Presets[0];
        SelectedDrsSrQuality = DrsSrQualityOptions.FirstOrDefault(p => p.Value == overrides.SrQuality) ?? DrsSrQualityOptions[0];
        SelectedDrsRrPreset = DrsRrPresetOptions.FirstOrDefault(p => p.Value == overrides.RrPreset) ?? DrsRrPresetOptions[0];
        SelectedDrsMfgCount = DrsMfgCountOptions.FirstOrDefault(p => p.Value == overrides.MfgCount) ?? DrsMfgCountOptions[0];
        PresetStatus = Message("Workspace.DriverProfile", GamePreset is { } preset ? Message(preset.LabelKey) : overrides.SrPreset);
    }

    private async Task SaveAllDrsOverridesAsync(CancellationToken token)
    {
        var game = SelectedLibraryGame!;
        var overrides = new DlssDrsOverrides(
            SrPreset: GamePreset?.Value ?? 0,
            SrQuality: SelectedDrsSrQuality?.Value ?? 0,
            RrPreset: SelectedDrsRrPreset?.Value ?? 0,
            MfgCount: SelectedDrsMfgCount?.Value ?? 0);

        var summary = $"SR: {GamePreset?.Label ?? "Default"} · Scale: {SelectedDrsSrQuality?.Label ?? "Default"} · RR: {SelectedDrsRrPreset?.Label ?? "Default"} · MFG: {SelectedDrsMfgCount?.Label ?? "Default"}";
        if (!Confirm(GetText("Workspace.ChangeNVIDIAApplicationProfile"), $"{game.Title}\n{game.Executable}\n{summary}"))
            return;

        await Task.Run(() => NvidiaProfiles.WriteDlssOverrides(ProfileExecutable(game), overrides), token);
        RecordGameHistory(game.Path, "DRS", GetText("History.DrsOverridesSaved"), summary);
        if (SelectedLibraryGame?.Id == game.Id)
            await ReadAllDrsOverridesAsync(CancellationToken.None);
        Toast = Status = Message("Workspace.SavedDLSSPresetInTheNVIDIAProfile");
    }

    private async Task ApplyRecommendedDrsAsync(CancellationToken token)
    {
        var game = SelectedLibraryGame!;
        var advice = HardwareAdvisorService.Evaluate(detectedGeForce?.Name ?? gpuDisplayName, detectedGeForce?.Version, game.Inventory);
        if (advice.RecommendedDrsPreset is not { } recommendedPreset) return;

        var exePath = ProfileExecutable(game);
        var current = await Task.Run(() => NvidiaProfiles.ReadDlssOverrides(exePath), token) ?? new DlssDrsOverrides();
        var hasRr = game.Inventory?.Dlls.Any(d => !d.ModComponent && d.Kind == "RR") == true;
        var next = current with
        {
            SrPreset = recommendedPreset,
            RrPreset = hasRr ? recommendedPreset : current.RrPreset
        };

        var summary = hasRr ? "SR: Latest/Transformer (K) · RR: Latest/Transformer" : "SR: Latest/Transformer (K)";
        if (!Confirm(GetText("Workspace.ChangeNVIDIAApplicationProfile"), $"{game.Title}\n{game.Executable}\n{summary}"))
            return;

        await Task.Run(() => NvidiaProfiles.WriteDlssOverrides(exePath, next), token);
        RecordGameHistory(game.Path, "DRS", GetText("History.DrsOverridesSaved"), summary);
        if (SelectedLibraryGame?.Id == game.Id)
            await ReadAllDrsOverridesAsync(CancellationToken.None);
        Toast = Status = Message("Drs.ApplyRecommendedSuccess");
    }

    private async Task ResetAllDrsOverridesAsync(CancellationToken token)
    {
        var game = SelectedLibraryGame!;
        if (!Confirm(GetText("Drs.ResetTitle"), GetText("Drs.ResetConfirm", game.Title)))
            return;

        await Task.Run(() => NvidiaProfiles.ResetDlssOverrides(ProfileExecutable(game)), token);
        RecordGameHistory(game.Path, "DRS", GetText("History.DrsOverridesReset"));
        if (SelectedLibraryGame?.Id == game.Id)
            await ReadAllDrsOverridesAsync(CancellationToken.None);
        Toast = Status = Message("Drs.ResetSuccess");
    }

    private async Task ExportGameProfileAsync(CancellationToken token)
    {
        var row = SelectedLibraryGame!;
        var dialog = new SaveFileDialog
        {
            Title = GetText("Profile.ExportTitle"),
            Filter = "DLSS Manager Profile (*.dlssprofile.json)|*.dlssprofile.json|JSON (*.json)|*.json",
            FileName = SanitizeFileName(row.Title) + ".dlssprofile.json"
        };
        if (dialog.ShowDialog() != true) return;

        var dllTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (row.Inventory is not null)
        {
            foreach (var dll in row.Inventory.Dlls.Where(d => !d.ModComponent && d.Kind is "SR" or "FG" or "RR" or "XeSS" or "FSR"))
            {
                if (!string.IsNullOrWhiteSpace(dll.Version) && !dllTargets.ContainsKey(dll.Kind))
                    dllTargets[dll.Kind] = dll.Version;
            }
        }

        var iniProfiles = IniProfiles();
        var sm86Overrides = ReadIniOverridesMap(iniProfiles, IniMod.Sm86, row.Path);
        var optiOverrides = ReadIniOverridesMap(iniProfiles, IniMod.OptiScaler, row.Path);

        DlssDrsOverrides? drs = null;
        if (row.Executable.Length > 0)
        {
            try { drs = await Task.Run(() => NvidiaProfiles.ReadDlssOverrides(ProfileExecutable(row)), token); }
            catch (IOException) { }
        }

        var profile = new ShareableGameProfile(
            GameProfileService.CurrentFormat,
            DateTimeOffset.UtcNow,
            row.Title,
            row.Launcher,
            dllTargets,
            Unlocker: UnlockerInstalled || sm86Overrides.Count > 0
                ? new ShareableModProfile(UnlockerInstalled, unlocker?.Proxy, sm86Overrides.Count > 0 ? new(sm86Overrides) : null)
                : null,
            OptiScaler: OptiInstalled || optiOverrides.Count > 0
                ? new ShareableModProfile(OptiInstalled, optiInstalledProxy, optiOverrides.Count > 0 ? new(optiOverrides) : null)
                : null,
            DrsOverrides: drs is { HasAnyOverride: true }
                ? new ShareableDrsProfile(drs.SrPreset, drs.SrQuality, drs.RrPreset, drs.MfgCount > 0 ? 1u : 0u, drs.MfgCount)
                : null);

        var json = GameProfileService.Serialize(profile);
        await File.WriteAllTextAsync(dialog.FileName, json, token);
        Toast = Status = Message("Profile.ExportedSuccess", Path.GetFileName(dialog.FileName));
    }

    private async Task ImportGameProfileAsync(CancellationToken token)
    {
        var row = SelectedLibraryGame!;
        var dialog = new OpenFileDialog
        {
            Title = GetText("Profile.ImportTitle"),
            Filter = "DLSS Manager Profile (*.dlssprofile.json)|*.dlssprofile.json|JSON (*.json)|*.json"
        };
        if (dialog.ShowDialog() != true) return;

        var json = await File.ReadAllTextAsync(dialog.FileName, token);
        var profile = GameProfileService.Deserialize(json);

        var summaryParts = new List<string>();
        if (profile.DllTargets.Count > 0)
            summaryParts.Add($"DLLs: {string.Join(", ", profile.DllTargets.Select(kv => $"{kv.Key} {kv.Value}"))}");
        if (profile.Unlocker?.IniOverrides is { Count: > 0 } u)
            summaryParts.Add($"SM86 INI: {u.Count}");
        if (profile.OptiScaler?.IniOverrides is { Count: > 0 } o)
            summaryParts.Add($"OptiScaler INI: {o.Count}");
        if (profile.DrsOverrides is not null)
            summaryParts.Add("NVIDIA DRS");

        if (!Confirm(GetText("Profile.ImportTitle"),
            GetText("Profile.ImportConfirm", profile.Title, row.Title, string.Join(" · ", summaryParts))))
            return;

        var appliedSteps = 0;

        // 1. Apply INI overrides
        var iniProfiles = IniProfiles();
        if (profile.Unlocker?.IniOverrides is { Count: > 0 } sm86Ov)
        {
            await Task.Run(() => SaveIniOverridesMap(iniProfiles, IniMod.Sm86, row.Path, sm86Ov), token);
            appliedSteps++;
        }
        if (profile.OptiScaler?.IniOverrides is { Count: > 0 } optiOv)
        {
            await Task.Run(() => SaveIniOverridesMap(iniProfiles, IniMod.OptiScaler, row.Path, optiOv), token);
            appliedSteps++;
        }

        // 2. Apply DRS overrides if executable is available
        if (profile.DrsOverrides is { } drs && row.Executable.Length > 0)
        {
            try
            {
                var drsObj = new DlssDrsOverrides(
                    drs.SrPreset ?? 0,
                    drs.SrQuality ?? 0,
                    drs.RrPreset ?? 0,
                    drs.MfgCount ?? 0);
                await Task.Run(() => NvidiaProfiles.WriteDlssOverrides(ProfileExecutable(row), drsObj), token);
                appliedSteps++;
            }
            catch (IOException e)
            {
                Notes = [.. Notes, $"DRS import skipped: {e.Message}"];
            }
        }

        // 3. Apply matching catalog DLLs if inventory is scanned and game is modifiable
        if (profile.DllTargets.Count > 0 && row.Inventory is { } game && game.AntiCheat is not { Length: > 0 })
        {
            if (CatalogEntries.Length == 0)
                await RefreshAndCacheCatalogAsync(token);

            var updates = new List<(DllFinding Dll, DllCatalogEntry Target)>();
            foreach (var (kind, ver) in profile.DllTargets)
            {
                var dll = game.Dlls.FirstOrDefault(d => !d.ModComponent && d.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase) && CanReplace(d));
                if (dll is null) continue;
                var target = CatalogEntries.FirstOrDefault(e =>
                    e.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase) &&
                    e.Version.ToString().Equals(ver, StringComparison.OrdinalIgnoreCase));
                if (target is not null)
                    updates.Add((dll, target));
            }
            if (updates.Count > 0)
            {
                await ApplyUpdatesAsync(game, [.. updates], token);
                appliedSteps += updates.Count;
            }
        }

        RecordGameHistory(row.Path, "Profile", GetText("History.ProfileImported", profile.Title),
            string.Join(" · ", summaryParts));
        RefreshInspector();
        Toast = Status = Message("Profile.ImportedSuccess", profile.Title, appliedSteps);
    }

    private static Dictionary<string, string> ReadIniOverridesMap(ModIniProfiles profiles, IniMod mod, string gamePath)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var p = profiles.Read(mod, gamePath);
        foreach (var setting in p.Values.Concat(p.Expert))
            map[$"{setting.Section}|{setting.Key}"] = setting.Value;
        return map;
    }

    private static void SaveIniOverridesMap(ModIniProfiles profiles, IniMod mod, string gamePath, Dictionary<string, string> overrides)
    {
        var settings = new List<IniSetting>();
        foreach (var (compound, value) in overrides)
        {
            var parts = compound.Split('|', 2);
            if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[0]) && !string.IsNullOrWhiteSpace(parts[1]))
                settings.Add(new IniSetting(parts[0].Trim(), parts[1].Trim(), value));
        }
        profiles.Save(mod, gamePath, new IniProfile([.. settings], []));
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return cleaned.Length == 0 ? "game-profile" : cleaned;
    }
}
