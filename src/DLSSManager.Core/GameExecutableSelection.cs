using System.Text.RegularExpressions;

namespace DLSSManager.Core;

public static partial class GameExecutableSelection
{
    private static readonly Dictionary<string, string> PreferredExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Sniper Elite: Resistance"] = "SniperResistance_dx12.exe",
        ["The Last of Us Part II Remastered"] = "tlou-ii.exe",
        ["Assassins Creed III Remastered"] = "ACIII.exe",
        ["Assassins Creed 1"] = "AssassinsCreed_Game.exe"
    };

    public static string? FromScan(ScanGame game)
    {
        if (game.Executable is { Length: > 0 } confirmed) return confirmed;
        var candidates = game.Alternatives.Where(IsCandidate).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var titleKey = game.Root.Title.Replace("™", "").Replace("®", "").Replace("'", "").Replace("’", "");
        if (PreferredExecutables.TryGetValue(titleKey, out var preferred))
        {
            var preferredPaths = candidates.Where(path => Path.GetFileName(path).Equals(preferred, StringComparison.OrdinalIgnoreCase)).ToArray();
            var rootMatch = preferredPaths.FirstOrDefault(path => string.Equals(Path.GetDirectoryName(path), game.Root.Path, StringComparison.OrdinalIgnoreCase));
            if (rootMatch is not null) return rootMatch;
            if (preferredPaths.Length == 1) return preferredPaths[0];
        }

        var names = candidates.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        candidates = candidates.Where(path =>
        {
            var name = Path.GetFileNameWithoutExtension(path);
            return !(name.StartsWith("Play", StringComparison.OrdinalIgnoreCase) && names.Contains(name[4..])) &&
                !names.Contains(name + "Game") &&
                !(name.EndsWith("_plus", StringComparison.OrdinalIgnoreCase) && names.Contains(name[..^5]));
        }).ToArray();
        if (candidates.Length == 1) return candidates[0];

        // Unreal packages put the runtime under Binaries/Win64 (or WinGDK) and bootstrap executables in the root folder.
        var runtimes = candidates.Where(IsUnrealRuntime).Take(2).ToArray();
        if (runtimes.Length == 1)
        {
            var others = candidates.Where(path => !IsUnrealRuntime(path)).ToArray();
            if (others.All(path =>
                Path.GetFileNameWithoutExtension(path).StartsWith("Play", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(path).Equals(Path.GetFileName(runtimes[0]), StringComparison.OrdinalIgnoreCase) ||
                IsRootBootstrapper(path, game.Root.Path, runtimes[0], others.Length)))
                return runtimes[0];
        }

        var title = game.Root.Title.Split(':', 2)[0];
        var words = TitleWord().Matches(title).Select(match => match.Value).ToArray();
        if (words.Length > 0)
        {
            var fullName = string.Concat(words);
            var initials = string.Concat(words.Select(word =>
                word.All(char.IsAsciiDigit) || word is "II" or "III" or "IV" or "VI" or "VII" or "VIII" or "IX"
                    ? word : word[..1]));
            var matches = candidates.Where(path =>
            {
                var name = string.Concat(TitleWord().Matches(Path.GetFileNameWithoutExtension(path)).Select(match => match.Value));
                return name.Equals(fullName, StringComparison.OrdinalIgnoreCase) ||
                    (initials.Length >= 3 && name.Equals(initials, StringComparison.OrdinalIgnoreCase));
            }).Take(2).ToArray();
            if (matches.Length == 1) return matches[0];
        }

        // Fall back to the unique candidate located right beside a native DLSS/FG/RR DLL.
        var nativeDllDirs = game.Dlls
            .Where(d => !d.ModComponent && d.Kind is "SR" or "FG" or "RR")
            .Select(d => Path.GetDirectoryName(d.Path))
            .Where(d => !string.IsNullOrEmpty(d))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (nativeDllDirs.Count > 0)
        {
            var besideDlls = candidates
                .Where(path => Path.GetDirectoryName(path) is { } dir && nativeDllDirs.Contains(dir))
                .Take(2)
                .ToArray();
            if (besideDlls.Length == 1) return besideDlls[0];
        }

        return null;
    }

    public static string? FindUnrealRuntimeForRootBootstrapper(ScanGame game, string selectedExecutable)
    {
        if (IsUnrealRuntime(selectedExecutable)) return null;
        var selectedDir = Path.GetDirectoryName(selectedExecutable);
        if (string.IsNullOrEmpty(selectedDir) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(selectedDir),
                Path.TrimEndingDirectorySeparator(game.Root.Path), StringComparison.OrdinalIgnoreCase))
            return null;

        // If native DLSS/FG DLLs already sit directly in the root folder, the root executable may be the real renderer.
        if (game.Dlls.Any(d => !d.ModComponent && d.Kind is "SR" or "FG" or "RR" &&
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(d.Path) ?? ""),
                Path.TrimEndingDirectorySeparator(game.Root.Path), StringComparison.OrdinalIgnoreCase)))
            return null;

        var all = new[] { game.Executable }.Concat(game.Alternatives).OfType<string>()
            .Where(IsCandidate).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var runtimes = all.Where(IsUnrealRuntime).Take(2).ToArray();
        return runtimes.Length == 1 ? runtimes[0] : null;
    }

    private static bool IsRootBootstrapper(string candidate, string rootPath, string runtime, int nonRuntimeCount)
    {
        var dir = Path.GetDirectoryName(candidate);
        var inRoot = !string.IsNullOrEmpty(dir) &&
            string.Equals(Path.TrimEndingDirectorySeparator(dir),
                Path.TrimEndingDirectorySeparator(rootPath), StringComparison.OrdinalIgnoreCase);
        if (!inRoot) return false;
        var runtimeName = Path.GetFileNameWithoutExtension(runtime);
        var stem = Path.GetFileNameWithoutExtension(candidate);
        return nonRuntimeCount == 1 ||
            runtimeName.EndsWith("-Shipping", StringComparison.OrdinalIgnoreCase) ||
            runtimeName.StartsWith(stem, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnrealRuntime(string path)
    {
        var parts = path.Split('\\', '/');
        return parts.Length >= 3 &&
            parts[^3].Equals("Binaries", StringComparison.OrdinalIgnoreCase) &&
            parts[^2] is var arch &&
            (arch.Equals("Win64", StringComparison.OrdinalIgnoreCase) || arch.Equals("WinGDK", StringComparison.OrdinalIgnoreCase)) &&
            (parts.Length < 4 || !parts[^4].Equals("Engine", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsCandidate(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var folders = path.Split('\\', '/');
        return !name.EndsWith("_helper", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith("-helper", StringComparison.OrdinalIgnoreCase) &&
            !folders.SkipLast(1).Any(folder => SupportFolder().IsMatch(folder)) &&
            !SupportExecutable().IsMatch(name);
    }

    [GeneratedRegex(@"[A-Za-z0-9]+")]
    private static partial Regex TitleWord();

    [GeneratedRegex(@"^(?:Redistributables|_CommonRedist|__Installer|DevTools|configtool|Installer_?Resources|Support|Detection|Register|CrashReporter)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SupportFolder();

    [GeneratedRegex(@"setup|redist|unins|crash|launcher|anticheat|protected_game|encoder|benchmark|config(?:uration)?tool|cefsubprocess|epicwebhelper|shadercompileworker|unreallightmass|bootstrappackagedgame|livecodingconsole|unitybugreporter|^bssndrpt(?:64)?$|^bugsplat(?:hd|64)?$|^cleanup$|^touchup$|^crs-|^send-presence$|^dedicatedserver$|^uplaybrowser$|^ffmpeg$|^7za$|^gdf(?:_rem|install)?$|^gefirewall(?:_rem)?$|^visconfig$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SupportExecutable();
}
