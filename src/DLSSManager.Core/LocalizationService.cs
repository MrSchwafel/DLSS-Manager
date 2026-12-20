using System.Globalization;
using System.Text.Json;

namespace DLSSManager.Core;

public static class LocalizationService
{
    public const string Auto = "auto";
    public const string German = "de";
    public const string English = "en";
    public const string French = "fr";
    public const string Spanish = "es";
    public const string Polish = "pl";
    public const string Italian = "it";
    public const string Portuguese = "pt";
    public const string ChineseSimplified = "zh";
    public const string Japanese = "ja";
    public const string Korean = "ko";

    public static IReadOnlyList<string> SupportedLanguages { get; } =
        [English, German, French, Spanish, Polish, Italian, Portuguese, ChineseSimplified, Japanese, Korean];

    private static readonly Dictionary<string, (CultureInfo Culture, IReadOnlyDictionary<string, string> Strings)> Catalogs = new()
    {
        [English] = (CultureInfo.GetCultureInfo("en-US"), Load(English)),
        [German] = (CultureInfo.GetCultureInfo("de-DE"), Load(German)),
        [French] = (CultureInfo.GetCultureInfo("fr-FR"), Load(French)),
        [Spanish] = (CultureInfo.GetCultureInfo("es-ES"), Load(Spanish)),
        [Polish] = (CultureInfo.GetCultureInfo("pl-PL"), Load(Polish)),
        [Italian] = (CultureInfo.GetCultureInfo("it-IT"), Load(Italian)),
        [Portuguese] = (CultureInfo.GetCultureInfo("pt-BR"), Load(Portuguese)),
        [ChineseSimplified] = (CultureInfo.GetCultureInfo("zh-CN"), Load(ChineseSimplified)),
        [Japanese] = (CultureInfo.GetCultureInfo("ja-JP"), Load(Japanese)),
        [Korean] = (CultureInfo.GetCultureInfo("ko-KR"), Load(Korean))
    };
    public static string SystemLanguage { get; } = ResolveLanguage(null, CultureInfo.CurrentUICulture);
    private static string language = SystemLanguage;
    public static string Language => Volatile.Read(ref language);
    public static CultureInfo Culture => Catalogs[Language].Culture;
    public static event EventHandler? LanguageChanged;

    public static string NormalizePreference(string? preference)
    {
        var code = preference?.Trim().Split('-', 2)[0].ToLowerInvariant();
        return code is not null && Catalogs.ContainsKey(code) ? code : Auto;
    }

    public static string ResolveLanguage(string? preference, CultureInfo systemCulture)
    {
        var selected = NormalizePreference(preference);
        if (selected != Auto) return selected;
        var system = systemCulture.TwoLetterISOLanguageName;
        return Catalogs.ContainsKey(system) ? system : English;
    }

    public static void SetPreference(string? preference)
    {
        var normalized = NormalizePreference(preference);
        var next = normalized == Auto ? SystemLanguage : normalized;
        if (Interlocked.Exchange(ref language, next) != next)
            LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string GetText(string key, params object?[] arguments)
    {
        var active = Language;
        var (culture, strings) = Catalogs[active];
        return Format(strings, key, culture, arguments) ??
            (active == English ? null : Format(Catalogs[English].Strings, key, culture, arguments)) ?? key;
    }

    private static string? Format(IReadOnlyDictionary<string, string> catalog, string key, CultureInfo culture, object?[] arguments)
    {
        if (!catalog.TryGetValue(key, out var format) || string.IsNullOrWhiteSpace(format)) return null;
        try { return arguments.Length == 0 ? format : string.Format(culture, format, arguments); }
        catch (FormatException) { return null; }
    }

    private static IReadOnlyDictionary<string, string> Load(string code)
    {
        using var stream = typeof(LocalizationService).Assembly
            .GetManifestResourceStream($"DLSSManager.Core.Localization.Strings.{code}.json");
        return stream is null ? new Dictionary<string, string>() :
            JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
    }
}
