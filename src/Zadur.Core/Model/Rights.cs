namespace Zadur.Core.Model;

public static class BookLicense
{
    public sealed record Known(
        string Id,
        string ShortName,
        string German,
        string English,
        string Path,
        bool IsPublicDomain = false)
    {
        public string Url(string language)
        {
            var isGerman = language.StartsWith("de", StringComparison.OrdinalIgnoreCase);
            return $"https://creativecommons.org/{Path}/{(isGerman ? "deed.de" : "")}";
        }
    }

    public static readonly IReadOnlyList<Known> KnownLicenses =
    [
        new("CC-BY-4.0", "CC BY 4.0", "Namensnennung 4.0 International", "Attribution 4.0 International", "licenses/by/4.0"),
        new("CC-BY-SA-4.0", "CC BY-SA 4.0", "Namensnennung – Weitergabe unter gleichen Bedingungen 4.0 International", "Attribution-ShareAlike 4.0 International", "licenses/by-sa/4.0"),
        new("CC-BY-ND-4.0", "CC BY-ND 4.0", "Namensnennung – Keine Bearbeitungen 4.0 International", "Attribution-NoDerivatives 4.0 International", "licenses/by-nd/4.0"),
        new("CC-BY-NC-4.0", "CC BY-NC 4.0", "Namensnennung – Nicht kommerziell 4.0 International", "Attribution-NonCommercial 4.0 International", "licenses/by-nc/4.0"),
        new("CC-BY-NC-SA-4.0", "CC BY-NC-SA 4.0", "Namensnennung – Nicht kommerziell – Weitergabe unter gleichen Bedingungen 4.0 International", "Attribution-NonCommercial-ShareAlike 4.0 International", "licenses/by-nc-sa/4.0"),
        new("CC-BY-NC-ND-4.0", "CC BY-NC-ND 4.0", "Namensnennung – Nicht kommerziell – Keine Bearbeitungen 4.0 International", "Attribution-NonCommercial-NoDerivatives 4.0 International", "licenses/by-nc-nd/4.0"),
        new("CC0-1.0", "CC0 1.0", "CC0 1.0 Universell (gemeinfrei)", "CC0 1.0 Universal (Public Domain)", "publicdomain/zero/1.0", IsPublicDomain: true),
    ];

    public static Known? FindKnown(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var trimmed = id.Trim();
        return KnownLicenses.FirstOrDefault(l => string.Equals(l.Id, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public static string Label(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return "Alle Rechte vorbehalten";
        var known = FindKnown(id);
        return known is not null ? $"{known.ShortName} – {known.German}" : id.Trim();
    }

    public static string Statement(string? id, string language, bool link = true)
    {
        var isGerman = language.StartsWith("de", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(id))
            return isGerman ? "Alle Rechte vorbehalten." : "All rights reserved.";

        var known = FindKnown(id);
        if (known is null)
            return isGerman ? $"Lizenz: {id.Trim()}" : $"License: {id.Trim()}";

        var url = known.Url(language);
        var urlPart = link ? $"<{url}>" : url;
        if (known.IsPublicDomain)
        {
            return isGerman
                ? $"Gemeinfrei nach {known.German} ({urlPart})."
                : $"Dedicated to the public domain under {known.English} ({urlPart}).";
        }

        return isGerman
            ? $"Lizenziert unter Creative Commons {known.German} ({known.ShortName}, {urlPart})."
            : $"Licensed under Creative Commons {known.English} ({known.ShortName}, {urlPart}).";
    }
}
