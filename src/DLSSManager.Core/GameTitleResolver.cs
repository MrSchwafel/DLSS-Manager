using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace DLSSManager.Core;

public sealed record UninstallEntry(string DisplayName, string? InstallLocation, string? DisplayIcon);

public static partial class GameTitleResolver
{
    private static readonly HashSet<string> GenericTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Unreal Engine", "UnrealEngine", "UE4", "UE5", "BootstrapPackagedGame",
        "Unity", "UnityPlayer", "Snowdrop", "Frostbite", "RE Engine", "REDengine",
        "Anvil", "Dunia", "Creation Engine", "CryEngine", "Godot", "Source",
        "Game", "Application", "Client", "Launcher", "Shipping", "Win64", "Win32",
        "Binaries", "Retail", "Release", "Debug", "Default", "Placeholder",
        "TODO", "MyGame", "Project", "Test", "Demo", "Base Profile", "Global",
        "Microsoft", "Windows", "DirectX"
    };

    private static readonly string[] GenericSubstrings =
    [
        "BootstrapPackagedGame",
        "Unreal Engine",
        "UnrealEngine",
        "CrashReport",
        "CrashHandler",
        "UnityCrashHandler"
    ];

    [GeneratedRegex(@"^v?\d+(?:\.\d+){1,3}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionOnlyRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    public static bool IsTrustedLauncher(string? launcher) =>
        launcher is "Steam" or "Epic" or "GOG";

    public static bool NeedsResolution(string? currentTitle, string gamePath, string? launcher)
    {
        if (string.IsNullOrWhiteSpace(currentTitle)) return true;
        if (IsTrustedLauncher(launcher)) return false;
        if (launcher is "Lokal" or "Manuell" or "Laufwerk") return true;
        var folderName = FolderName(gamePath);
        return folderName.Length > 0 && currentTitle.Trim().Equals(folderName, StringComparison.OrdinalIgnoreCase);
    }

    public static string Resolve(
        string gamePath,
        string? currentTitle,
        string? executablePath,
        IReadOnlyList<UninstallEntry>? uninstallEntries = null,
        Func<string, string?>? nvidiaProfileLookup = null,
        Func<string, (string? ProductName, string? FileDescription)>? versionInfoLookup = null,
        string? launcher = null)
    {
        var folderName = FolderName(gamePath);
        var fallback = string.IsNullOrWhiteSpace(currentTitle) ? folderName : currentTitle.Trim();
        if (!NeedsResolution(currentTitle, gamePath, launcher)) return fallback;

        // 1. Xbox / Game Pass MicrosoftGame.config (when not already resolved)
        if (ReadXboxDisplayName(gamePath) is { } xboxTitle && IsAcceptableCandidate(xboxTitle, executablePath, folderName))
            return xboxTitle;

        // 2. Windows Uninstall Registry (InstallLocation or DisplayIcon inside game folder)
        if (uninstallEntries is not null &&
            MatchUninstallEntry(gamePath, uninstallEntries) is { } uninstallTitle &&
            IsAcceptableCandidate(uninstallTitle, executablePath, folderName))
            return uninstallTitle;

        // 3. NVIDIA DRS official profile name (via nvapi64.dll callback)
        if (!string.IsNullOrWhiteSpace(executablePath) &&
            nvidiaProfileLookup?.Invoke(executablePath) is { } profileTitle &&
            CleanTitle(profileTitle) is { } cleanedProfile &&
            IsAcceptableCandidate(cleanedProfile, executablePath, folderName))
            return cleanedProfile;

        // 4. Executable PE Version Info (ProductName, then FileDescription)
        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            var (productName, fileDescription) = versionInfoLookup is not null
                ? versionInfoLookup(executablePath)
                : ReadExecutableVersionInfo(executablePath);

            if (CleanTitle(productName) is { } cleanedProduct &&
                IsAcceptableCandidate(cleanedProduct, executablePath, folderName))
                return cleanedProduct;

            if (CleanTitle(fileDescription) is { } cleanedDescription &&
                IsAcceptableCandidate(cleanedDescription, executablePath, folderName))
                return cleanedDescription;
        }

        return fallback;
    }

    public static ScanGame[] ResolveBatch(
        ScanGame[] games,
        IReadOnlyList<UninstallEntry>? uninstallEntries = null,
        Func<IEnumerable<string>, IReadOnlyDictionary<string, string>>? nvidiaProfileBatchLookup = null,
        Func<string, (string? ProductName, string? FileDescription)>? versionInfoLookup = null)
    {
        if (games.Length == 0) return games;

        var needs = new bool[games.Length];
        var anyNeeds = false;
        for (var i = 0; i < games.Length; i++)
        {
            needs[i] = NeedsResolution(games[i].Root.Title, games[i].Root.Path, games[i].Root.Launcher);
            if (needs[i]) anyNeeds = true;
        }
        if (!anyNeeds) return games;

        uninstallEntries ??= OperatingSystem.IsWindows() ? ReadUninstallEntries() : [];

        // First pass: cheap local sources (MicrosoftGame.config + Uninstall Registry)
        var resolvedTitles = new string?[games.Length];
        var executablesForNvapi = new List<string>();
        var primaryExecutables = new string?[games.Length];

        for (var i = 0; i < games.Length; i++)
        {
            if (!needs[i]) continue;
            var game = games[i];
            var folderName = FolderName(game.Root.Path);
            var exe = GameExecutableSelection.FromScan(game);
            primaryExecutables[i] = exe;

            var localTitle = Resolve(
                game.Root.Path,
                game.Root.Title,
                exe,
                uninstallEntries,
                nvidiaProfileLookup: null,
                versionInfoLookup: _ => (null, null),
                launcher: game.Root.Launcher);

            if (!string.IsNullOrWhiteSpace(localTitle) &&
                !localTitle.Equals(folderName, StringComparison.OrdinalIgnoreCase) &&
                !localTitle.Equals(game.Root.Title, StringComparison.OrdinalIgnoreCase))
            {
                resolvedTitles[i] = localTitle;
            }
            else if (!string.IsNullOrWhiteSpace(exe))
            {
                executablesForNvapi.Add(exe);
            }
        }

        // Second pass: single batched NVAPI session for remaining unresolved games
        IReadOnlyDictionary<string, string>? nvapiMap = null;
        if (executablesForNvapi.Count > 0 && nvidiaProfileBatchLookup is not null)
        {
            try { nvapiMap = nvidiaProfileBatchLookup(executablesForNvapi); }
            catch { nvapiMap = null; }
        }

        // Final pass: NVAPI result + PE FileVersionInfo fallback
        var updated = new ScanGame[games.Length];
        for (var i = 0; i < games.Length; i++)
        {
            var game = games[i];
            if (!needs[i])
            {
                updated[i] = game;
                continue;
            }

            var title = resolvedTitles[i];
            if (title is null)
            {
                var exe = primaryExecutables[i];
                Func<string, string?>? nvLookup = nvapiMap is not null
                    ? path => nvapiMap.TryGetValue(path, out var name) ? name : null
                    : null;

                title = Resolve(
                    game.Root.Path,
                    game.Root.Title,
                    exe,
                    uninstallEntries: [],
                    nvidiaProfileLookup: nvLookup,
                    versionInfoLookup: versionInfoLookup,
                    launcher: game.Root.Launcher);
            }

            updated[i] = !string.IsNullOrWhiteSpace(title) && !title.Equals(game.Root.Title, StringComparison.Ordinal)
                ? game with { Root = game.Root with { Title = title } }
                : game;
        }

        return updated;
    }

    public static string? ReadXboxDisplayName(string gamePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(gamePath) || !Path.IsPathFullyQualified(gamePath)) return null;
            var root = SafePaths.Root(gamePath);
            var config = SafePaths.Child(root, "MicrosoftGame.config");
            if (!File.Exists(config))
            {
                var contentConfig = SafePaths.Child(root, "Content/MicrosoftGame.config");
                if (!File.Exists(contentConfig)) return null;
                config = contentConfig;
            }

            var doc = XDocument.Load(config);
            var name = doc.Descendants()
                .FirstOrDefault(x => x.Name.LocalName == "ShellVisuals")?
                .Attribute("DefaultDisplayName")?.Value;
            if (string.IsNullOrWhiteSpace(name) ||
                name.TrimStart().StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                return null;
            return CleanTitle(name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Xml.XmlException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    public static string? FindUbisoftDisplayName(string installId)
    {
        if (string.IsNullOrWhiteSpace(installId)) return null;
        var subKeyPath = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Uplay Install {installId}";
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var key = baseKey.OpenSubKey(subKeyPath);
                    if (key?.GetValue("DisplayName") is string name && CleanTitle(name) is { } cleaned)
                        return cleaned;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            }
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    public static UninstallEntry[] ReadUninstallEntries()
    {
        var results = new List<UninstallEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const string uninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var parent = baseKey.OpenSubKey(uninstallPath);
                    if (parent is null) continue;
                    foreach (var name in parent.GetSubKeyNames())
                    {
                        try
                        {
                            using var sub = parent.OpenSubKey(name);
                            if (sub?.GetValue("DisplayName") is not string displayName || string.IsNullOrWhiteSpace(displayName))
                                continue;
                            var installLocation = sub.GetValue("InstallLocation") as string;
                            var displayIcon = sub.GetValue("DisplayIcon") as string;
                            if (string.IsNullOrWhiteSpace(installLocation) && string.IsNullOrWhiteSpace(displayIcon))
                                continue;

                            var dedupeKey = $"{displayName}|{installLocation}|{displayIcon}";
                            if (seen.Add(dedupeKey))
                                results.Add(new(displayName.Trim(), installLocation?.Trim(), displayIcon?.Trim()));
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            }
        }

        return [.. results];
    }

    internal static string? MatchUninstallEntry(string gamePath, IReadOnlyList<UninstallEntry> entries)
    {
        if (entries.Count == 0 || string.IsNullOrWhiteSpace(gamePath) || !Path.IsPathFullyQualified(gamePath))
            return null;

        string normalizedGamePath;
        try { normalizedGamePath = NormalizePath(gamePath); }
        catch (ArgumentException) { return null; }

        // Also allow matching parent folder when Xbox installs into <Game>\Content
        string? xboxParent = null;
        if (Path.GetFileName(normalizedGamePath).Equals("Content", StringComparison.OrdinalIgnoreCase))
            xboxParent = Path.GetDirectoryName(normalizedGamePath);

        string? iconMatch = null;
        foreach (var entry in entries)
        {
            if (CleanTitle(entry.DisplayName) is not { } displayName) continue;

            if (!string.IsNullOrWhiteSpace(entry.InstallLocation))
            {
                var installDir = NormalizeCandidatePath(entry.InstallLocation);
                if (installDir is not null &&
                    (installDir.Equals(normalizedGamePath, StringComparison.OrdinalIgnoreCase) ||
                     (xboxParent is not null && installDir.Equals(xboxParent, StringComparison.OrdinalIgnoreCase))))
                {
                    return displayName;
                }
            }

            if (iconMatch is null && !string.IsNullOrWhiteSpace(entry.DisplayIcon))
            {
                var iconPath = ExtractIconPath(entry.DisplayIcon);
                if (iconPath is not null && IsPathInside(normalizedGamePath, iconPath))
                    iconMatch = displayName;
            }
        }

        return iconMatch;
    }

    internal static (string? ProductName, string? FileDescription) ReadExecutableVersionInfo(string executablePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
                return (null, null);
            var info = FileVersionInfo.GetVersionInfo(executablePath);
            return (info.ProductName, info.FileDescription);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return (null, null);
        }
    }

    internal static string? CleanTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var cleaned = raw.Replace('\0', ' ').Trim();
        cleaned = MultiSpaceRegex().Replace(cleaned, " ");
        return cleaned.Length == 0 ? null : cleaned;
    }

    internal static bool IsAcceptableCandidate(string candidate, string? executablePath, string folderName)
    {
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Length < 3) return false;
        if (VersionOnlyRegex().IsMatch(candidate)) return false;
        if (candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        if (GenericTitles.Contains(candidate)) return false;
        foreach (var sub in GenericSubstrings)
            if (candidate.Contains(sub, StringComparison.OrdinalIgnoreCase)) return false;

        // Don't replace folder name with the exact same text
        if (folderName.Length > 0 && candidate.Equals(folderName, StringComparison.OrdinalIgnoreCase))
            return false;

        // Avoid replacing a folder name with an equally cryptic exe stem like "afop" or "Game-Win64-Shipping"
        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            var exeStem = Path.GetFileNameWithoutExtension(executablePath);
            if (candidate.Equals(exeStem, StringComparison.OrdinalIgnoreCase) &&
                (!candidate.Contains(' ') || candidate.EndsWith("-Shipping", StringComparison.OrdinalIgnoreCase)))
                return false;
        }

        return true;
    }

    internal static string? ExtractIconPath(string displayIcon)
    {
        var text = displayIcon.Trim();
        if (text.Length == 0) return null;

        if (text.StartsWith('"'))
        {
            var closing = text.IndexOf('"', 1);
            text = closing > 1 ? text[1..closing] : text.Trim('"');
        }
        else
        {
            var comma = text.LastIndexOf(',');
            if (comma > 0 && int.TryParse(text[(comma + 1)..].Trim(), out _))
                text = text[..comma];
        }

        return NormalizeCandidatePath(text);
    }

    private static string? NormalizeCandidatePath(string raw)
    {
        var trimmed = raw.Trim().Trim('"');
        if (trimmed.Length == 0 || !Path.IsPathFullyQualified(trimmed)) return null;
        try { return NormalizePath(trimmed); }
        catch (ArgumentException) { return null; }
    }

    private static string NormalizePath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsPathInside(string rootDir, string filePath)
    {
        if (filePath.Equals(rootDir, StringComparison.OrdinalIgnoreCase)) return true;
        return filePath.StartsWith(rootDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string FolderName(string path) =>
        string.IsNullOrWhiteSpace(path) ? "" : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
}
