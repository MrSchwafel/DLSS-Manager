using static DLSSManager.Core.LocalizationService;
using System.IO;
using System.Windows.Input;
using DLSSManager.Core;

namespace DLSSManager.App;

public sealed record BackupRow(ScanGame Game, DllFinding Dll)
{
    public string File => Path.GetFileName(Dll.Path) + ".bak";
    public string Target => Dll.Path;
    public LocalizedText Size => LocalizedText.Message("Recovery.BackupSizeValue", Dll.BackupSize / 1024d);
    public LocalizedText Saved => Dll.BackupDate is { } saved
        ? LocalizedText.Message("Recovery.BackupDateValue", saved.ToLocalTime()) : "—";
    public string Type => Dll.Kind switch
    {
        "SR" => "DLSS",
        "FG" or "RR" or "FSR" or "XeSS" => Dll.Kind,
        _ => Path.GetFileName(Dll.Path).ToLowerInvariant() switch
        {
            "nvngx_dlss.dll" => "DLSS",
            "nvngx_dlssg.dll" => "FG",
            "nvngx_dlssd.dll" => "RR",
            string name when name.StartsWith("amd_fidelityfx_", StringComparison.Ordinal) => "FSR",
            string name when name.StartsWith("libxess", StringComparison.Ordinal) => "XeSS",
            _ => "DLL"
        }
    };
}

public sealed record BackupGame(ScanRoot Root, int Count, BackupRow[] Rows, bool Expanded)
{
    public string ShortPath => Root.Path.Length > 72 ? $"{Root.Path[..24]}…{Root.Path[^47..]}" : Root.Path;
}

public sealed partial class LibraryViewModel
{
    private string backupQuery = "";
    private int backupMode;

    public BackupRow[] Backups { get; private set; } = [];
    public BackupGame[] BackupGames { get; private set; } = [];
    public long TotalBackupBytes => Backups.Sum(b => Math.Max(0L, b.Dll.BackupSize));
    public string TotalBackupSizeLabel => TotalBackupBytes >= 1048576
        ? $"{TotalBackupBytes / 1048576d:N1} MB"
        : $"{TotalBackupBytes / 1024d:N0} KB";
    public string RecoverySummary =>
        (Backups.Length == 1 ? GetText("Recovery.OneBackup") : GetText("Recovery.Backups", Backups.Length)) + " · " +
        (BackupGameCount == 1 ? GetText("BatchUpdate.Game") : GetText("BatchUpdate.Games", BackupGameCount)) +
        (Backups.Length > 0 ? $" · {TotalBackupSizeLabel}" : "");
    public bool HasVisibleBackups => BackupGames.Length > 0;
    public string BackupEmptyMessage => Backups.Length == 0 ? GetText("Recovery.NoOriginalBackupsAvailable") : GetText("Recovery.NoBackupsMatchTheSearch");
    private int BackupGameCount { get; set; }

    public string BackupQuery
    {
        get => backupQuery;
        set
        {
            if (backupQuery == value) return;
            Set(ref backupQuery, value);
            FilterBackupGames();
        }
    }

    public int BackupMode
    {
        get => backupMode;
        set
        {
            if (backupMode == value) return;
            Set(ref backupMode, value);
            FilterBackupGames();
        }
    }

    public ICommand RestoreFile { get; private set; } = null!;
    public ICommand RestoreGame { get; private set; } = null!;
    public ICommand RestoreAllGames { get; private set; } = null!;
    public ICommand DeleteBackup { get; private set; } = null!;
    public ICommand CleanAllBackups { get; private set; } = null!;

    private void InitializeRecoveryCommands()
    {
        RestoreFile = new Command(row => ExecuteRestore([(BackupRow)row!]), row => !IsBusy && row is BackupRow);
        RestoreGame = new Command(card => ExecuteRestore(Backups
            .Where(row => SamePath(row.Game.Root.Path, ((BackupGame)card!).Root.Path)).ToArray()),
            card => !IsBusy && card is BackupGame);
        RestoreAllGames = new Command(() => ExecuteRestore(Backups), () => !IsBusy && Backups.Length > 0);
        DeleteBackup = new Command(row => DeleteBackupAsync((BackupRow)row!), row => !IsBusy && row is BackupRow);
        CleanAllBackups = new Command(() => CleanAllBackupsAsync(), () => !IsBusy && Backups.Length > 0);
    }

    private void RefreshBackups()
    {
        Backups = inventories.Values.SelectMany(game => game.Dlls.Where(dll => dll.HasOriginalBackup)
            .Select(dll => new BackupRow(game, dll)))
            .OrderBy(row => row.Game.Root.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(row => row.File, StringComparer.OrdinalIgnoreCase).ToArray();
        BackupGameCount = Backups.Select(row => row.Game.Root.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        FilterBackupGames();
        Notify(nameof(TotalBackupBytes));
        Notify(nameof(TotalBackupSizeLabel));
        Notify(nameof(RecoverySummary));
        Notify(nameof(BackupBadge));
        NotifyStorageSummary();
    }

    private void FilterBackupGames()
    {
        var query = BackupQuery.Trim();
        BackupGames = Backups.GroupBy(row => row.Game.Root.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var root = group.First().Game.Root;
                var gameMatches = root.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    root.Path.Contains(query, StringComparison.OrdinalIgnoreCase);
                var rows = group.Where(row => gameMatches ||
                    row.File.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    row.Type.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
                return new BackupGame(root, group.Count(), rows, BackupMode == 0 || query.Length > 0);
            })
            .Where(game => game.Rows.Length > 0).ToArray();
        Notify(nameof(BackupGames));
        Notify(nameof(HasVisibleBackups));
        Notify(nameof(BackupEmptyMessage));
    }

    private Task DeleteBackupAsync(BackupRow row) => RunAsync(async token =>
    {
        if (!Confirm(GetText("Recovery.PermanentlyDeleteBackupFile"), GetText("Recovery.BakPermanentlyDeleteThisOriginalBackup", row.Target))) return;
        var installation = InstallationFor(row.Game);
        await Task.Run(() => CreateTransactions().DeleteOriginalBackup(installation,
            Path.GetRelativePath(installation.Root, row.Target), row.Dll.BackupSize, row.Dll.BackupDate, token), token);
        await RefreshGameInventoryAsync(row.Game, installation.Executables[0]);
        Toast = Status = Message("Recovery.Deleted", row.File);
    });

    private Task CleanAllBackupsAsync() => RunAsync(async token =>
    {
        var snapshot = Backups.ToArray();
        if (snapshot.Length == 0) return;
        if (!Confirm(
            GetText("Recovery.CleanAllBackupsTitle"),
            GetText("Recovery.CleanAllBackupsConfirm", snapshot.Length, TotalBackupSizeLabel)))
            return;

        var deleted = 0;
        var skipped = 0;
        long freedBytes = 0;
        var processed = 0;

        foreach (var group in snapshot.GroupBy(b => b.Game.Root.Path, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var game = group.First().Game;
            var groupDeleted = 0;
            try
            {
                var installation = InstallationFor(game);
                foreach (var row in group)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        await Task.Run(() => CreateTransactions().DeleteOriginalBackup(installation,
                            Path.GetRelativePath(installation.Root, row.Target),
                            row.Dll.BackupSize, row.Dll.BackupDate, token), token);
                        deleted++;
                        groupDeleted++;
                        freedBytes += Math.Max(0L, row.Dll.BackupSize);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        Notes = [.. Notes, $"{game.Root.Title} ({row.File}): {e.Message}"];
                        skipped++;
                    }
                    processed++;
                    Percent = 100d * processed / snapshot.Length;
                }
                if (groupDeleted > 0)
                    await RefreshGameInventoryAsync(game, installation.Executables[0]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Notes = [.. Notes, $"{game.Root.Title}: {e.Message}"];
                skipped += group.Count() - groupDeleted;
            }
        }

        Percent = 100;
        await RefreshRecoveryAsync(CancellationToken.None, reportStatus: false);
        Toast = Status = skipped > 0
            ? Message("Recovery.CleanedAllPartial", deleted, freedBytes / 1048576d, skipped)
            : Message("Recovery.CleanedAllSuccess", deleted, freedBytes / 1048576d);
    });
}
