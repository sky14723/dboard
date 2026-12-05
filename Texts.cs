using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Markup;

namespace DBoard;

public static class Texts
{
    private static readonly Lazy<IReadOnlyDictionary<string, string>> English = new(() =>
    {
        using var stream = typeof(Texts).Assembly.GetManifestResourceStream("DBoard.LanguageFallback")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    });

    private static readonly Lazy<IReadOnlyDictionary<string, string>> Selected = new(LoadPack);

    public static string Get(string key) => Selected.Value.TryGetValue(key, out var value)
        ? value : English.Value.GetValueOrDefault(key, key);

    public static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, Get(key), args);

    private static IReadOnlyDictionary<string, string> LoadPack()
    {
        string language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ko" ? "ko-KR" : "en-US";
        try
        {
            using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Languages", $"{language}.json"));
            return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? English.Value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return English.Value;
        }
    }
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class TextExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Texts.Get(key);
}
