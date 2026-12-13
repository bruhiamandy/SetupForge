using System.Text.Json;

namespace Forge.Core;

internal sealed record InstallerLanguage(int Id, Dictionary<string, string> Strings)
{
    internal const int CodePage = 1252;

    internal static bool IsSupported(string culture) => culture is "en-US" or "es-ES";

    internal static InstallerLanguage Load(string culture)
    {
        if (!IsSupported(culture))
            throw new ArgumentException("Unsupported installer language.", nameof(culture));
        using var resource = typeof(InstallerLanguage).Assembly.GetManifestResourceStream($"Forge.Core.Localization.{culture}.json")
            ?? throw new InvalidOperationException($"Missing installer locale '{culture}'.");
        return new InstallerLanguage(culture == "es-ES" ? 3082 : 1033,
            JsonSerializer.Deserialize<Dictionary<string, string>>(resource)!);
    }

    internal string this[string key] => Strings[key];
}
