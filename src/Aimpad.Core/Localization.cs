using System.Globalization;

namespace Aimpad.Core;

public static partial class L
{
    public const string Auto = "Auto";
    public const string ZhCn = "zh-CN";
    public const string ZhTw = "zh-TW";
    public const string EnUs = "en-US";
    public const string JaJp = "ja-JP";
    public const string KoKr = "ko-KR";

    public static readonly string[] SupportedLanguages = [ZhCn, ZhTw, EnUs, JaJp, KoKr];
    public static readonly string[] LanguageOptions = [Auto, .. SupportedLanguages];

    private static volatile string currentLanguage = Resolve(Auto);

    public static string CurrentLanguage => currentLanguage;

    public static bool IsValidPreference(string? value) =>
        Array.IndexOf(LanguageOptions, value) >= 0;

    public static string Resolve(string? preference, CultureInfo? systemCulture = null)
    {
        if (preference is not null && Array.IndexOf(SupportedLanguages, preference) >= 0) return preference;
        var name = (systemCulture ?? CultureInfo.CurrentUICulture).Name;
        if (name.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase))
            return ZhTw;
        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return ZhCn;
        if (name.StartsWith("ja", StringComparison.OrdinalIgnoreCase)) return JaJp;
        if (name.StartsWith("ko", StringComparison.OrdinalIgnoreCase)) return KoKr;
        return EnUs;
    }

    public static void SetLanguage(string? preference, CultureInfo? systemCulture = null)
    {
        currentLanguage = Resolve(preference, systemCulture);
    }

    public static IReadOnlyDictionary<string, string> TableOf(string languageCode) => languageCode switch
    {
        ZhCn => ZhCnTable,
        ZhTw => ZhTwTable,
        EnUs => EnUsTable,
        JaJp => JaJpTable,
        KoKr => KoKrTable,
        _ => EnUsTable
    };

    public static string Get(string key)
    {
        if (TableOf(currentLanguage).TryGetValue(key, out var value)) return value;
        if (EnUsTable.TryGetValue(key, out value)) return value;
        if (ZhCnTable.TryGetValue(key, out value)) return value;
        return key;
    }

    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.InvariantCulture, Get(key), args);
}
