using System.Text.RegularExpressions;

namespace DLSSManager.Core;

public enum GpuTier
{
    Unknown,
    Rtx50,
    Rtx40,
    Rtx30,
    Rtx20,
    NvidiaLegacy,
    Amd,
    Intel
}

public sealed record HardwareRecommendation(
    GpuTier Tier,
    string GpuDisplayName,
    string SummaryKey,
    object?[] SummaryArgs,
    string? DriverWarningKey,
    object?[] DriverWarningArgs,
    uint? RecommendedDrsPreset,
    bool SuggestSm86,
    bool SuggestOptiScaler,
    bool SuggestDlss4Transformer);

public static partial class HardwareAdvisorService
{
    public static readonly Version MinDlss4Driver = new(572, 16);
    public static readonly Version MinModernDlssDriver = new(566, 0);

    public static GpuTier ClassifyGpu(string? gpuName)
    {
        if (string.IsNullOrWhiteSpace(gpuName)) return GpuTier.Unknown;
        var name = gpuName.Trim();

        if (Rtx50Pattern().IsMatch(name)) return GpuTier.Rtx50;
        if (Rtx40Pattern().IsMatch(name)) return GpuTier.Rtx40;
        if (Rtx30Pattern().IsMatch(name)) return GpuTier.Rtx30;
        if (Rtx20Pattern().IsMatch(name)) return GpuTier.Rtx20;

        if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Quadro", StringComparison.OrdinalIgnoreCase))
            return GpuTier.NvidiaLegacy;

        if (name.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
            return GpuTier.Amd;

        if (name.Contains("Intel", StringComparison.OrdinalIgnoreCase) &&
            (name.Contains("Arc", StringComparison.OrdinalIgnoreCase) ||
             name.Contains("Iris", StringComparison.OrdinalIgnoreCase) ||
             name.Contains("UHD", StringComparison.OrdinalIgnoreCase) ||
             name.Contains("Graphics", StringComparison.OrdinalIgnoreCase)))
            return GpuTier.Intel;

        return GpuTier.Unknown;
    }

    public static HardwareRecommendation Evaluate(string? gpuName, Version? nvidiaDriverVersion, ScanGame? game = null)
    {
        var tier = ClassifyGpu(gpuName);
        var displayName = string.IsNullOrWhiteSpace(gpuName) ? "GPU" : gpuName.Trim();
        var hasNativeFg = game?.Dlls.Any(d => d.Kind == "FG" && !d.ModComponent) == true;
        var hasNativeDlss = game?.Dlls.Any(d => d.Kind is "SR" or "FG" or "RR" && !d.ModComponent) == true;

        string? driverWarnKey = null;
        object?[] driverWarnArgs = [];
        if (nvidiaDriverVersion is not null && tier is GpuTier.Rtx50 or GpuTier.Rtx40 or GpuTier.Rtx30 or GpuTier.Rtx20)
        {
            if (nvidiaDriverVersion < MinDlss4Driver)
            {
                driverWarnKey = "Hardware.DriverWarningDlss4";
                driverWarnArgs = [$"{nvidiaDriverVersion.Major}.{nvidiaDriverVersion.Minor:00}", $"{MinDlss4Driver.Major}.{MinDlss4Driver.Minor:00}"];
            }
        }

        return tier switch
        {
            GpuTier.Rtx50 => new HardwareRecommendation(
                tier, displayName,
                "Hardware.AdviceRtx50", [displayName],
                driverWarnKey, driverWarnArgs,
                RecommendedDrsPreset: 0x00FFFFFF,
                SuggestSm86: false,
                SuggestOptiScaler: false,
                SuggestDlss4Transformer: true),

            GpuTier.Rtx40 => new HardwareRecommendation(
                tier, displayName,
                hasNativeFg ? "Hardware.AdviceRtx40WithFg" : "Hardware.AdviceRtx40", [displayName],
                driverWarnKey, driverWarnArgs,
                RecommendedDrsPreset: 0x00FFFFFF,
                SuggestSm86: hasNativeFg,
                SuggestOptiScaler: false,
                SuggestDlss4Transformer: true),

            GpuTier.Rtx30 or GpuTier.Rtx20 => new HardwareRecommendation(
                tier, displayName,
                hasNativeFg ? "Hardware.AdviceRtx2030WithFg"
                    : hasNativeDlss ? "Hardware.AdviceRtx2030WithDlss" : "Hardware.AdviceRtx2030",
                [displayName],
                driverWarnKey, driverWarnArgs,
                RecommendedDrsPreset: 0x00FFFFFF,
                SuggestSm86: hasNativeFg,
                SuggestOptiScaler: !hasNativeFg,
                SuggestDlss4Transformer: true),

            GpuTier.NvidiaLegacy => new HardwareRecommendation(
                tier, displayName,
                "Hardware.AdviceNvidiaLegacy", [displayName],
                driverWarnKey, driverWarnArgs,
                RecommendedDrsPreset: null,
                SuggestSm86: false,
                SuggestOptiScaler: true,
                SuggestDlss4Transformer: false),

            GpuTier.Amd or GpuTier.Intel => new HardwareRecommendation(
                tier, displayName,
                "Hardware.AdviceNonNvidia", [displayName],
                null, [],
                RecommendedDrsPreset: null,
                SuggestSm86: false,
                SuggestOptiScaler: true,
                SuggestDlss4Transformer: false),

            _ => new HardwareRecommendation(
                tier, displayName,
                "Hardware.AdviceUnknown", [],
                null, [],
                RecommendedDrsPreset: null,
                SuggestSm86: false,
                SuggestOptiScaler: false,
                SuggestDlss4Transformer: false)
        };
    }

    [GeneratedRegex(@"\bRTX\s*(?:PRO\s*)?50\d{2}\b", RegexOptions.IgnoreCase)]
    private static partial Regex Rtx50Pattern();

    [GeneratedRegex(@"\bRTX\s*(?:PRO\s*|ADA\s*)?40\d{2}\b", RegexOptions.IgnoreCase)]
    private static partial Regex Rtx40Pattern();

    [GeneratedRegex(@"\bRTX\s*30\d{2}\b", RegexOptions.IgnoreCase)]
    private static partial Regex Rtx30Pattern();

    [GeneratedRegex(@"\bRTX\s*20\d{2}\b", RegexOptions.IgnoreCase)]
    private static partial Regex Rtx20Pattern();
}
