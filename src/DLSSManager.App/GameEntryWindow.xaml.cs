using static DLSSManager.Core.LocalizationService;
using System.IO;
using System.Windows;
using DLSSManager.Core;
using Microsoft.Win32;

namespace DLSSManager.App;

public partial class GameEntryWindow : Window
{
    private readonly LibraryRow? original;
    public LibraryRow? Entry { get; private set; }

    public GameEntryWindow(LibraryRow? original, string defaultProxy)
    {
        InitializeComponent();
        this.original = original;
        DefaultProxy = defaultProxy;
        TitleInput.Text = original?.Title ?? "";
        PathInput.Text = original?.Path ?? "";
        ExeInput.Text = original?.Executable ?? "";
        ArgumentsInput.Text = original?.Arguments ?? "";
        IconInput.Text = original?.Icon ?? "";
    }

    private void PickFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(this) != true) return;
        PathInput.Text = dialog.FolderName;
        if (TitleInput.Text.Trim().Length == 0)
        {
            var resolved = GameTitleResolver.Resolve(
                dialog.FolderName,
                null,
                ExeInput.Text.Trim() is { Length: > 0 } exe ? exe : null,
                OperatingSystem.IsWindows() ? GameTitleResolver.ReadUninstallEntries() : null,
                NvidiaProfiles.ResolveProfileName);
            if (!string.IsNullOrWhiteSpace(resolved)) TitleInput.Text = resolved;
        }
    }

    private string DefaultProxy { get; }

    private void PickExe(object sender, RoutedEventArgs e)
    {
        Pick(ExeInput, GetText("GameEntry.ProgramsExe"));
        if (ExeInput.Text.Length == 0) return;
        if (PathInput.Text.Length == 0)
            PathInput.Text = Path.GetDirectoryName(ExeInput.Text) ?? "";
        var folder = (PathInput.Text ?? "").Trim();
        var folderName = folder.Length > 0 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) : "";
        var currentTitle = TitleInput.Text.Trim();
        if (currentTitle.Length == 0 || (folderName.Length > 0 && currentTitle.Equals(folderName, StringComparison.OrdinalIgnoreCase)))
        {
            var resolved = folder.Length > 0
                ? GameTitleResolver.Resolve(
                    folder,
                    null,
                    ExeInput.Text,
                    OperatingSystem.IsWindows() ? GameTitleResolver.ReadUninstallEntries() : null,
                    NvidiaProfiles.ResolveProfileName)
                : null;
            if (!string.IsNullOrWhiteSpace(resolved) &&
                !resolved.Equals(folderName, StringComparison.OrdinalIgnoreCase))
                TitleInput.Text = resolved;
            else if (currentTitle.Length == 0)
                TitleInput.Text = Path.GetFileNameWithoutExtension(ExeInput.Text);
        }
    }
    private void PickIcon(object sender, RoutedEventArgs e) => Pick(IconInput, LibraryRow.IconFilter);

    private void Pick(System.Windows.Controls.TextBox field, string filter)
    {
        var dialog = new OpenFileDialog { InitialDirectory = PathInput.Text, Filter = filter };
        if (dialog.ShowDialog(this) == true) field.Text = dialog.FileName;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            var title = TitleInput.Text.Trim();
            var folder = PathInput.Text.Trim();
            var exe = ExeInput.Text.Trim();
            var icon = IconInput.Text.Trim();
            if (title.Length == 0 || !Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
                throw new IOException(GetText("GameEntry.AGameTitleAndAnExistingInstallation"));
            folder = SafePaths.Root(folder);
            if (exe.Length != 0 && (!Path.IsPathFullyQualified(exe) || !File.Exists(exe) ||
                !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !SafePaths.Contains(folder, exe)))
                throw new IOException(GetText("GameEntry.TheGameExecutableMustBeInsideThe"));
            if (icon.Length != 0 && (!Path.IsPathFullyQualified(icon) || !File.Exists(icon) ||
                Path.GetExtension(icon).ToLowerInvariant() is not (".ico" or ".png" or ".jpg" or ".jpeg" or ".exe" or ".dll")))
                throw new IOException(GetText("GameEntry.SelectAnExistingImageFileForThe"));
            Entry = new(title, folder, original?.Proxy ?? DefaultProxy, exe, Id: original?.Id ?? Guid.NewGuid(),
                Icon: icon.Length == 0 ? null : icon, Ignored: original?.Ignored ?? false,
                Launcher: original?.Launcher ?? "Lokal", Arguments: ArgumentsInput.Text, Overlay: original?.Overlay ?? false);
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        { ErrorText.Text = ex.Message; }
    }
}
