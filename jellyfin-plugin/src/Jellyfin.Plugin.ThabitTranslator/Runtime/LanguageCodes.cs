using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.ThabitTranslator.Runtime;

/// <summary>
/// Minimal ISO-639-1 (2 letter) &lt;-&gt; ISO-639-2/T (3 letter) mapping for the
/// languages this plugin deals with, including the ISO-639-2/B aliases.
///
/// Jellyfin hands us 3-letter codes ("ara"), the ThabitTranslator library works
/// with 2-letter codes ("ar"), and the saved file name must be the 2-letter form
/// (&lt;stem&gt;.ar.srt).
///
/// The 2-letter set in <see cref="Iso2Codes"/> mirrors <c>_ISO2_CODES</c> in
/// <c>src/core/thabit_translator/core/paths.py</c>, which is the source of
/// truth: a language added there must be added here too.
///
/// Note the deliberate asymmetry with the Python side: <see cref="ToIso2"/>
/// passes an unknown 2-letter code through unchanged (see
/// <c>ParseListNormalizesDeduplicatesAndKeepsOrder</c> in the tests), because
/// ISO-639-1 has more languages than this plugin knows by name and dropping a
/// real one would be worse than letting a typo surface as "no subtitle found".
/// Use <see cref="IsIso2"/> when a caller genuinely needs validation.
/// </summary>
public static class LanguageCodes
{
    /// <summary>
    /// Every ISO-639-1 code, transcribed from <c>_ISO2_CODES</c> in
    /// <c>src/core/thabit_translator/core/paths.py</c>. Used by
    /// <see cref="IsIso2"/>; not consulted by <see cref="ToIso2"/>.
    /// </summary>
    private static readonly HashSet<string> Iso2Codes = new(StringComparer.Ordinal)
    {
        "aa", "ab", "ae", "af", "ak", "am", "an", "ar", "as", "av", "ay", "az",
        "ba", "be", "bg", "bi", "bm", "bn", "bo", "br", "bs", "ca", "ce", "ch",
        "co", "cr", "cs", "cu", "cv", "cy", "da", "de", "dv", "dz", "ee", "el",
        "en", "eo", "es", "et", "eu", "fa", "ff", "fi", "fj", "fo", "fr", "fy",
        "ga", "gd", "gl", "gn", "gu", "gv", "ha", "he", "hi", "ho", "hr", "ht",
        "hu", "hy", "hz", "ia", "id", "ie", "ig", "ii", "ik", "io", "is", "it",
        "iu", "ja", "jv", "ka", "kg", "ki", "kj", "kk", "kl", "km", "kn", "ko",
        "kr", "ks", "ku", "kv", "kw", "ky", "la", "lb", "lg", "li", "ln", "lo",
        "lt", "lu", "lv", "mg", "mh", "mi", "mk", "ml", "mn", "mr", "ms", "mt",
        "my", "na", "nb", "nd", "ne", "ng", "nl", "nn", "no", "nr", "nv", "ny",
        "oc", "oj", "om", "or", "os", "pa", "pi", "pl", "ps", "pt", "qu", "rm",
        "rn", "ro", "ru", "rw", "sa", "sc", "sd", "se", "sg", "si", "sk", "sl",
        "sm", "sn", "so", "sq", "sr", "ss", "st", "su", "sv", "sw", "ta", "te",
        "tg", "th", "ti", "tk", "tl", "tn", "to", "tr", "ts", "tt", "tw", "ty",
        "ug", "uk", "ur", "uz", "ve", "vi", "vo", "wa", "wo", "xh", "yi", "yo",
        "za", "zh", "zu"
    };

    private static readonly Dictionary<string, string> Iso2To3 = new(StringComparer.Ordinal)
    {
        ["af"] = "afr", ["am"] = "amh", ["ar"] = "ara", ["az"] = "aze", ["be"] = "bel",
        ["bg"] = "bul", ["bn"] = "ben", ["bs"] = "bos", ["ca"] = "cat", ["cs"] = "ces",
        ["cy"] = "cym", ["da"] = "dan", ["de"] = "deu", ["el"] = "ell", ["en"] = "eng",
        ["es"] = "spa", ["et"] = "est", ["eu"] = "eus", ["fa"] = "fas", ["fi"] = "fin",
        ["fr"] = "fra", ["ga"] = "gle", ["gl"] = "glg", ["gu"] = "guj", ["he"] = "heb",
        ["hi"] = "hin", ["hr"] = "hrv", ["hu"] = "hun", ["hy"] = "hye", ["id"] = "ind",
        ["ig"] = "ibo", ["is"] = "isl", ["it"] = "ita", ["ja"] = "jpn", ["ka"] = "kat",
        ["kk"] = "kaz", ["km"] = "khm", ["kn"] = "kan", ["ko"] = "kor", ["ky"] = "kir",
        ["lo"] = "lao", ["lt"] = "lit", ["lv"] = "lav", ["mk"] = "mkd", ["ml"] = "mal",
        ["mn"] = "mon", ["mr"] = "mar", ["ms"] = "msa", ["my"] = "mya", ["ne"] = "nep",
        ["nl"] = "nld", ["no"] = "nor", ["pa"] = "pan", ["pl"] = "pol", ["pt"] = "por",
        ["ro"] = "ron", ["ru"] = "rus", ["si"] = "sin", ["sk"] = "slk", ["sl"] = "slv",
        ["sn"] = "sna", ["so"] = "som", ["sq"] = "sqi", ["sr"] = "srp", ["st"] = "sot",
        ["sv"] = "swe", ["sw"] = "swa", ["ta"] = "tam", ["te"] = "tel", ["tg"] = "tgk",
        ["th"] = "tha", ["tk"] = "tuk", ["tn"] = "tsn", ["tr"] = "tur", ["ug"] = "uig",
        ["uk"] = "ukr", ["ur"] = "urd", ["uz"] = "uzb", ["vi"] = "vie", ["xh"] = "xho",
        ["yo"] = "yor", ["zh"] = "zho", ["zu"] = "zul"
    };

    // ISO-639-2/B (bibliographic) codes -> the /T (terminologic) code we use.
    private static readonly Dictionary<string, string> Iso3Aliases = new(StringComparer.Ordinal)
    {
        ["alb"] = "sqi", ["arm"] = "hye", ["baq"] = "eus", ["bur"] = "mya",
        ["chi"] = "zho", ["cze"] = "ces", ["dut"] = "nld", ["fre"] = "fra",
        ["geo"] = "kat", ["ger"] = "deu", ["gre"] = "ell", ["ice"] = "isl",
        ["mac"] = "mkd", ["mao"] = "mri", ["may"] = "msa", ["per"] = "fas",
        ["rum"] = "ron", ["slo"] = "slk", ["tib"] = "bod", ["wel"] = "cym"
    };

    private static readonly Dictionary<string, string> Iso3To2 =
        Iso2To3.ToDictionary(static pair => pair.Value, static pair => pair.Key, StringComparer.Ordinal);

    /// <summary>
    /// Normalizes any ISO-639 code (2 or 3 letters, any case, /B or /T form) to
    /// the 2-letter form, or null when it is not a language code we know.
    /// </summary>
    public static string? ToIso2(string? code)
    {
        var normalized = Normalize(code);
        if (normalized is null)
        {
            return null;
        }

        if (normalized.Length == 2)
        {
            return normalized;
        }

        if (Iso3To2.TryGetValue(normalized, out var iso2))
        {
            return iso2;
        }

        if (Iso3Aliases.TryGetValue(normalized, out var alias) && Iso3To2.TryGetValue(alias, out var fromAlias))
        {
            return fromAlias;
        }

        return null;
    }

    /// <summary>
    /// Normalizes any ISO-639 code to the 3-letter /T form, or null when unknown.
    /// </summary>
    public static string? ToIso3(string? code)
    {
        var normalized = Normalize(code);
        if (normalized is null)
        {
            return null;
        }

        if (normalized.Length == 3)
        {
            // Keep unknown 3-letter codes as-is: the caller prefers showing what
            // Jellyfin sent over dropping the language entirely.
            return Iso3Aliases.TryGetValue(normalized, out var alias) ? alias : normalized;
        }

        return Iso2To3.TryGetValue(normalized, out var iso3) ? iso3 : null;
    }

    /// <summary>
    /// The 3-letter form to show in Jellyfin's UI, falling back to the input.
    /// </summary>
    public static string DisplayThreeLetter(string? code)
        => ToIso3(code) ?? code?.Trim().ToLowerInvariant() ?? string.Empty;

    /// <summary>
    /// True when <paramref name="code"/> is a real ISO-639-1 code, i.e. one of
    /// the two-letter codes in <see cref="Iso2Codes"/>. Unlike
    /// <see cref="ToIso2"/>, which passes an unknown two-letter token through
    /// unchanged, this rejects it - use it where a phantom language would be
    /// harmful (a filename token such as the "AI" marker).
    /// </summary>
    public static bool IsIso2(string? code)
    {
        var normalized = Normalize(code);
        return normalized is { Length: 2 } && Iso2Codes.Contains(normalized);
    }

    /// <summary>
    /// Parses a comma/semicolon/whitespace separated list of language codes into
    /// distinct, normalized 2-letter codes (input order kept).
    /// </summary>
    public static IReadOnlyList<string> ParseList(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return Array.Empty<string>();
        }

        var result = new List<string>();
        foreach (var raw in csv.Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var iso2 = ToIso2(raw);
            if (iso2 is not null && !result.Contains(iso2, StringComparer.Ordinal))
            {
                result.Add(iso2);
            }
        }

        return result;
    }

    private static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var trimmed = code.Trim().ToLowerInvariant();
        return trimmed.Length is 2 or 3 ? trimmed : null;
    }
}
