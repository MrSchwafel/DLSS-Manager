using System.Runtime.Versioning;
using System.Xml.Linq;
using Microsoft.Win32;

namespace DLSSManager.Core;

public static class WindowsLauncherDiscovery
{
    [SupportedOSPlatform("windows")]
    public static IEnumerable<ScanRoot> Installed(Action<string> warning, CancellationToken token)
    {
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            foreach (var (keyPath, launcher, pathKey, titleKey, exeKey) in new[]
            {
                (@"SOFTWARE\GOG.com\Games", "GOG", "path", "gameName", "exe"),
                (@"SOFTWARE\Ubisoft\Launcher\Installs", "Ubisoft Connect", "InstallDir", "DisplayName", "Executable")
            })
            {
                using var parent = machine.OpenSubKey(keyPath);
                foreach (var id in parent?.GetSubKeyNames() ?? [])
                {
                    token.ThrowIfCancellationRequested();
                    using var game = parent?.OpenSubKey(id);
                    if (game?.GetValue(pathKey) is not string path || !Path.IsPathFullyQualified(path)) continue;
                    var normalized = NormalizeDiscoveryPath(path);
                    if (!seenPaths.Add(normalized)) continue;
                    var executable = game.GetValue(exeKey) as string;
                    if (executable is not null && Path.IsPathFullyQualified(executable))
                        executable = Path.GetRelativePath(path, executable);
                    var title = game.GetValue(titleKey) as string;
                    if (string.IsNullOrWhiteSpace(title) && launcher == "Ubisoft Connect")
                        title = GameTitleResolver.FindUbisoftDisplayName(id);
                    if (string.IsNullOrWhiteSpace(title))
                        title = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                    yield return new(title, path, launcher, executable);
                }
            }

            // Rockstar Games Launcher (HKLM\SOFTWARE\Rockstar Games\*)
            using (var rockstar = machine.OpenSubKey(@"SOFTWARE\Rockstar Games"))
            {
                foreach (var subName in rockstar?.GetSubKeyNames() ?? [])
                {
                    token.ThrowIfCancellationRequested();
                    if (IsLauncherSelfEntry(subName)) continue;
                    using var sub = rockstar?.OpenSubKey(subName);
                    var path = sub?.GetValue("InstallFolder") as string ?? sub?.GetValue("InstallLocation") as string;
                    if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Directory.Exists(path)) continue;
                    if (!seenPaths.Add(NormalizeDiscoveryPath(path))) continue;
                    yield return new(subName.Trim(), path.Trim(), "Rockstar");
                }
            }

            // EA App / Origin (HKLM\SOFTWARE\EA Games\* and HKLM\SOFTWARE\Electronic Arts\*)
            foreach (var eaRoot in new[] { @"SOFTWARE\EA Games", @"SOFTWARE\Electronic Arts" })
            {
                using var ea = machine.OpenSubKey(eaRoot);
                foreach (var subName in ea?.GetSubKeyNames() ?? [])
                {
                    token.ThrowIfCancellationRequested();
                    if (IsLauncherSelfEntry(subName)) continue;
                    using var sub = ea?.OpenSubKey(subName);
                    var path = sub?.GetValue("Install Dir") as string ?? sub?.GetValue("InstallDir") as string;
                    if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Directory.Exists(path)) continue;
                    if (!seenPaths.Add(NormalizeDiscoveryPath(path))) continue;
                    var title = sub?.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(title)) title = subName.Trim();
                    yield return new(title.Trim(), path.Trim(), "EA App");
                }
            }

            // Battle.net, EA App & Rockstar via Windows Uninstall Registry
            using (var uninstall = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
            {
                foreach (var subName in uninstall?.GetSubKeyNames() ?? [])
                {
                    token.ThrowIfCancellationRequested();
                    using var entry = uninstall?.OpenSubKey(subName);
                    var publisher = entry?.GetValue("Publisher") as string;
                    var displayName = entry?.GetValue("DisplayName") as string;
                    var launcher = ClassifyUninstallLauncher(publisher, displayName);
                    if (launcher is null) continue;
                    var path = entry?.GetValue("InstallLocation") as string;
                    if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Directory.Exists(path)) continue;
                    if (!seenPaths.Add(NormalizeDiscoveryPath(path))) continue;
                    var title = string.IsNullOrWhiteSpace(displayName)
                        ? Path.GetFileName(Path.TrimEndingDirectorySeparator(path))
                        : displayName.Trim();
                    yield return new(title, path.Trim(), launcher);
                }
            }
        }

        foreach (var drive in GameDrives())
        {
            token.ThrowIfCancellationRequested();
            var marker = Path.Combine(drive, ".GamingRoot");
            var xbox = Path.Combine(drive, "XboxGames");
            try
            {
                if (File.Exists(marker) && new FileInfo(marker).Length is >= 10 and <= 4096)
                {
                    var bytes = File.ReadAllBytes(marker);
                    if (bytes.AsSpan(0, 4).SequenceEqual("RGBX"u8))
                    {
                        var relative = System.Text.Encoding.Unicode.GetString(bytes, 8, bytes.Length - 8).Trim('\0', '\\');
                        if (relative.Length > 0) xbox = SafePaths.Child(drive, relative);
                    }
                }
            }
            catch (IOException e) { warning(e.Message); }
            foreach (var game in XboxGames(xbox, warning, token)) yield return game;
        }
    }

    public static string? ClassifyUninstallLauncher(string? publisher, string? displayName)
    {
        if (string.IsNullOrWhiteSpace(publisher) || IsLauncherSelfEntry(displayName)) return null;
        if (publisher.Contains("Blizzard Entertainment", StringComparison.OrdinalIgnoreCase))
            return "Battle.net";
        if (publisher.Contains("Electronic Arts", StringComparison.OrdinalIgnoreCase))
            return "EA App";
        if (publisher.Contains("Rockstar Games", StringComparison.OrdinalIgnoreCase))
            return "Rockstar";
        return null;
    }

    private static bool IsLauncherSelfEntry(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        var n = name.Trim();
        return n.Equals("Battle.net", StringComparison.OrdinalIgnoreCase) ||
               n.Equals("Blizzard Battle.net", StringComparison.OrdinalIgnoreCase) ||
               n.Equals("EA app", StringComparison.OrdinalIgnoreCase) ||
               n.Equals("EA Desktop", StringComparison.OrdinalIgnoreCase) ||
               n.Equals("Origin", StringComparison.OrdinalIgnoreCase) ||
               n.Equals("Launcher", StringComparison.OrdinalIgnoreCase) ||
               n.Equals("Rockstar Games Launcher", StringComparison.OrdinalIgnoreCase) ||
               n.Equals("Rockstar Games Social Club", StringComparison.OrdinalIgnoreCase) ||
               n.Equals("Social Club", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDiscoveryPath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));

    public static bool IsXboxSaveEntry(string path) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(path)).Equals("GameSave", StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<ScanRoot> XboxGames(string library, Action<string> warning, CancellationToken token)
    {
        foreach (var game in Directories(library, warning))
        {
            token.ThrowIfCancellationRequested();
            if (IsXboxSaveEntry(game)) continue;
            var content = Path.Combine(game, "Content");
            var root = Directory.Exists(content) ? content : game;
            var executable = XboxExecutable(root, warning);
            if (executable is not null)
            {
                var title = GameTitleResolver.ReadXboxDisplayName(root) ?? Path.GetFileName(game);
                yield return new(title, root, "Xbox / Game Pass", executable);
            }
        }
    }

    public static string[] GameDrives() => DriveInfo.GetDrives()
        .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
        .Select(d => d.RootDirectory.FullName).ToArray();

    public static string[] Directories(string path, Action<string> warning)
    {
        try
        {
            if (!Directory.Exists(path)) return [];
            SafePaths.RejectLinks(path);
            return Directory.GetDirectories(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warning(e.Message);
            return [];
        }
    }

    private static string? XboxExecutable(string root, Action<string> warning)
    {
        try
        {
            var config = SafePaths.Child(SafePaths.Root(root), "MicrosoftGame.config");
            if (!File.Exists(config)) return null;
            return XDocument.Load(config).Descendants()
                .FirstOrDefault(x => x.Name.LocalName == "Executable")?.Attribute("Name")?.Value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            warning(e.Message);
            return null;
        }
    }
}
