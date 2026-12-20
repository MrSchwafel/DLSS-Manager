using System.Text.Json;

namespace DLSSManager.Core;

public sealed record ShareableModProfile(
    bool Installed,
    string? Proxy,
    Dictionary<string, string>? IniOverrides = null);

public sealed record ShareableDrsProfile(
    uint? SrPreset = null,
    uint? SrQuality = null,
    uint? RrPreset = null,
    uint? FgOverride = null,
    uint? MfgCount = null);

public sealed record ShareableGameProfile(
    string Format,
    DateTimeOffset ExportedAtUtc,
    string Title,
    string? Launcher,
    Dictionary<string, string> DllTargets,
    ShareableModProfile? Unlocker = null,
    ShareableModProfile? OptiScaler = null,
    ShareableDrsProfile? DrsOverrides = null);

public static class GameProfileService
{
    public const string CurrentFormat = "dlss-manager-game-profile-v1";
    public const int MaxProfileBytes = 256 * 1024;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly HashSet<string> AllowedDllKinds = new(StringComparer.OrdinalIgnoreCase)
        { "SR", "FG", "RR", "XeSS", "FSR" };

    public static string Serialize(ShareableGameProfile profile)
    {
        var sanitized = Sanitize(profile);
        return JsonSerializer.Serialize(sanitized, Json);
    }

    public static ShareableGameProfile Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("Profile JSON is empty.");
        if (json.Length > MaxProfileBytes)
            throw new InvalidDataException("Profile JSON exceeds maximum allowed size.");

        var parsed = JsonSerializer.Deserialize<ShareableGameProfile>(json)
            ?? throw new InvalidDataException("Could not parse game profile.");
        if (!string.Equals(parsed.Format, CurrentFormat, StringComparison.Ordinal))
            throw new InvalidDataException($"Unsupported profile format: {parsed.Format}");
        if (string.IsNullOrWhiteSpace(parsed.Title))
            throw new InvalidDataException("Profile is missing a game title.");

        return Sanitize(parsed);
    }

    private static ShareableGameProfile Sanitize(ShareableGameProfile profile)
    {
        var dlls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (profile.DllTargets is not null)
        {
            foreach (var (kind, ver) in profile.DllTargets)
            {
                if (AllowedDllKinds.Contains(kind) && !string.IsNullOrWhiteSpace(ver) && ver.Length <= 64)
                    dlls[kind] = ver.Trim();
            }
        }

        static ShareableModProfile? CleanMod(ShareableModProfile? mod)
        {
            if (mod is null) return null;
            var proxy = string.IsNullOrWhiteSpace(mod.Proxy) ? null : Path.GetFileName(mod.Proxy.Trim());
            Dictionary<string, string>? overrides = null;
            if (mod.IniOverrides is { Count: > 0 })
            {
                overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (k, v) in mod.IniOverrides)
                {
                    if (!string.IsNullOrWhiteSpace(k) && k.Contains('|') && k.Length <= 160 && v is not null && v.Length <= 512)
                        overrides[k.Trim()] = v.Trim();
                }
            }
            return new ShareableModProfile(mod.Installed, proxy, overrides);
        }

        return new ShareableGameProfile(
            CurrentFormat,
            profile.ExportedAtUtc == default ? DateTimeOffset.UtcNow : profile.ExportedAtUtc,
            profile.Title.Trim(),
            string.IsNullOrWhiteSpace(profile.Launcher) ? null : profile.Launcher.Trim(),
            dlls,
            CleanMod(profile.Unlocker),
            CleanMod(profile.OptiScaler),
            profile.DrsOverrides);
    }
}
