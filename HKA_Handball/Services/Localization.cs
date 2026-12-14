using System.Globalization;
using System.Text.Json;
using Microsoft.Maui.Controls.Xaml;

namespace HKA_Handball.Services;

public sealed record AppLanguage(string Code, string NativeName);

public static class Localization
{
    const string PreferenceKey = "app-language";
    public static IReadOnlyList<AppLanguage> Languages { get; } = Array.AsReadOnly<AppLanguage>(
    [
        new("en", "English"), new("zh-Hans", "简体中文"), new("hi", "हिन्दी"),
        new("es", "Español"), new("ar", "العربية الفصحى"), new("fr", "Français"),
        new("bn", "বাংলা"), new("pt", "Português"), new("id", "Bahasa Indonesia"),
        new("ur", "اردو"), new("ru", "Русский"), new("de", "Deutsch"), new("ja", "日本語"),
        new("pcm", "Naijá"), new("ar-EG", "العربية المصرية"), new("mr", "मराठी"),
        new("vi", "Tiếng Việt"), new("te", "తెలుగు"), new("sv", "Svenska"),
        new("da", "Dansk"), new("nb", "Norsk bokmål"), new("hr", "Hrvatski"),
        new("hu", "Magyar"), new("sl", "Slovenščina"), new("is", "Íslenska"),
        new("nl", "Nederlands"), new("ro", "Română"), new("sr-Latn", "Srpski (latinica)")
    ]);

    static readonly CultureInfo DeviceCulture = CultureInfo.CurrentUICulture;
    static readonly Dictionary<string, string> English = ReadCatalog("en");
    static Dictionary<string, string> _catalog = English;
    static CultureInfo _formatCulture = CultureInfo.InvariantCulture;

    public static string? OverrideCode { get; private set; }
    public static string ActiveCode { get; private set; } = "en";
    public static bool IsRightToLeft => ActiveCode is "ar" or "ar-EG" or "ur";
    public static FlowDirection TextDirection => IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public static void Initialize() => Apply(FindExact(Preferences.Default.Get(PreferenceKey, "")));

    public static void Select(string? code)
    {
        string? chosen = FindExact(code);
        if (chosen is null)
            Preferences.Default.Remove(PreferenceKey);
        else
            Preferences.Default.Set(PreferenceKey, chosen);
        Apply(chosen);
    }

    public static string ResolveSystemLanguage(string cultureName)
    {
        string[] parts = cultureName.Replace('_', '-').Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "en";
        string primary = parts[0].ToLowerInvariant();
        if (primary == "zh") return "zh-Hans"; // The approved Chinese catalog is Simplified.
        if (primary is "nb" or "no") return "nb";
        if (primary == "sr") return "sr-Latn"; // The approved Serbian catalog uses Latin script.
        if (primary == "ar" && parts.Skip(1).Any(part => part.Equals("EG", StringComparison.OrdinalIgnoreCase)))
            return "ar-EG";
        if (primary == "in") return "id";
        return FindExact(primary) ?? "en";
    }

    static string? FindExact(string? code) =>
        Languages.FirstOrDefault(language => language.Code.Equals(code, StringComparison.OrdinalIgnoreCase))?.Code;

    static void Apply(string? code)
    {
        OverrideCode = code;
        ActiveCode = code ?? ResolveSystemLanguage(DeviceCulture.Name);
        _catalog = ActiveCode == "en" ? English : ReadCatalog(ActiveCode);
        // Formatting is independent of resource lookup. Some platforms lack PCM culture data.
        try { _formatCulture = CultureInfo.GetCultureInfo(ActiveCode); }
        catch (CultureNotFoundException) { _formatCulture = CultureInfo.InvariantCulture; }
    }

    static Dictionary<string, string> ReadCatalog(string code)
    {
        try
        {
            using var stream = typeof(Localization).Assembly.GetManifestResourceStream($"HKA_Handball.Localization.{code}.json");
            if (stream is not null)
                return JsonSerializer.Deserialize(stream, CatalogJsonContext.Default.DictionaryStringString) ?? [];
        }
        catch (JsonException ex)
        {
            System.Diagnostics.Debug.WriteLine($"Invalid localization catalog {code}: {ex.Message}");
        }
        System.Diagnostics.Debug.WriteLine($"Localization catalog missing or empty: {code}");
        return [];
    }

    public static string Text(string key) =>
        _catalog.TryGetValue(key, out string? text) && !string.IsNullOrWhiteSpace(text)
            ? text : English.GetValueOrDefault(key, key);

    public static string Format(string key, params object[] args)
    {
        try { return string.Format(_formatCulture, Text(key), args); }
        catch (FormatException) { return string.Format(CultureInfo.InvariantCulture, English[key], args); }
    }

    public static string DifficultyName(Difficulty difficulty) => Text(difficulty switch
    {
        Difficulty.Easy => "DifficultyEasy",
        Difficulty.Hard => "DifficultyHard",
        _ => "DifficultyMedium"
    });

    // Let platform text engines shape and select fallback glyphs. Set paragraph direction for
    // mixed-script canvas strings without mirroring the canvas or reversing team score order.
    public static string CanvasParagraph(string text) => IsRightToLeft ? $"\u200F\u202B{text}\u202C" : text;
    public static string LeftToRightRun(string text) => IsRightToLeft ? $"\u2066{text}\u2069" : text;
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class CatalogJsonContext : System.Text.Json.Serialization.JsonSerializerContext { }

[AcceptEmptyServiceProvider]
public sealed class LocExtension : IMarkupExtension<string>
{
    public string Key { get; set; } = "";
    public string ProvideValue(IServiceProvider serviceProvider) => Localization.Text(Key);
    object IMarkupExtension.ProvideValue(IServiceProvider serviceProvider) => ProvideValue(serviceProvider);
}
