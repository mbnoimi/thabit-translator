using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Jellyfin.Plugin.ThabitTranslator.Runtime;

/// <summary>
/// The one authority for the subtitle file names this project produces and
/// recognises, ported in intent from <c>AI_TAG</c>, <c>SYNCED_TAG</c>,
/// <c>NOSYNC_TAG</c>, <c>format_output_path</c>, <c>_subtitle_base</c> and
/// <c>subtitle_language</c> in
/// <c>src/core/thabit_translator/core/paths.py</c>.
///
/// <c>core/paths.py</c> is the source of truth: when the Python grammar changes,
/// this file must change with it. The grammar it mirrors:
///
///   producer              | output name
///   ----------------------|-----------------------------------
///   exact-hash download   | &lt;stem&gt;.&lt;iso2&gt;.srt
///   Argos translation     | &lt;stem&gt;.AI.&lt;iso2&gt;.srt
///   Vosk STT              | &lt;stem&gt;.AI.&lt;iso2&gt;.srt
///   ffsubsync succeeded   | &lt;stem&gt;.synced.&lt;iso2&gt;.srt
///   ffsubsync failed      | &lt;stem&gt;.nosync.&lt;iso2&gt;.srt
///
/// Jellyfin itself, when it saves a downloaded subtitle, uses
/// <c>&lt;stem&gt;.&lt;iso2&gt;.srt</c> plus optional flag/index suffixes such as
/// <c>.forced</c>, <c>.hi</c> or <c>.0</c>. <see cref="OccupiesLanguage"/> is
/// deliberately a superset of <see cref="IsLibraryOutput"/> so a duplicate is
/// never missed - skipping a run is cheap, clobbering or re-downloading is not.
///
/// Every method is pure and does no I/O beyond <see cref="FindOutputs"/>, so
/// the whole grammar is unit-testable without a filesystem.
/// </summary>
public static class SubtitleNaming
{
    /// <summary>Marker for subtitles produced by the AI steps (Argos or Vosk). Mirrors <c>AI_TAG</c>.</summary>
    public const string AiTag = "AI";

    /// <summary>Marker for a download aligned by ffsubsync. Mirrors <c>SYNCED_TAG</c>.</summary>
    public const string SyncedTag = "synced";

    /// <summary>Marker for a download ffsubsync could not align. Mirrors <c>NOSYNC_TAG</c>.</summary>
    public const string NosyncTag = "nosync";

    private static readonly string[] MarkerTags = { AiTag, SyncedTag, NosyncTag };

    /// <summary>
    /// Flags Jellyfin appends when it saves a subtitle, e.g.
    /// <c>Show.en.forced.srt</c>. Used only by <see cref="OccupiesLanguage"/>.
    /// </summary>
    private static readonly string[] HostFlags =
    {
        "forced", "default", "hi", "hearingimpaired", "hearingimpair"
    };

    /// <summary>
    /// The four names <c>auto</c> mode probes for one video/language, in the
    /// same order as <c>auto_workflow._run_folder</c>'s <c>output_candidates</c>:
    /// plain, AI, synced, nosync.
    /// </summary>
    public static IReadOnlyList<string> OutputNames(string stem, string iso2)
    {
        if (string.IsNullOrEmpty(stem))
        {
            throw new ArgumentException("A stem is required.", nameof(stem));
        }

        if (!LanguageCodes.IsIso2(iso2))
        {
            throw new ArgumentException("Language must be a 2 letter ISO-639-1 code.", nameof(iso2));
        }

        var language = iso2.ToLowerInvariant();
        return new[]
        {
            stem + "." + language + ".srt",
            stem + "." + AiTag + "." + language + ".srt",
            stem + "." + SyncedTag + "." + language + ".srt",
            stem + "." + NosyncTag + "." + language + ".srt"
        };
    }

    /// <summary>
    /// True when <paramref name="fileName"/> is exactly one of the four names
    /// <see cref="OutputNames"/> produces for <paramref name="stem"/> and
    /// <paramref name="iso2"/> - i.e. this library made it.
    /// </summary>
    public static bool IsLibraryOutput(string? fileName, string stem, string iso2)
    {
        if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(stem) || !LanguageCodes.IsIso2(iso2))
        {
            return false;
        }

        var language = iso2.ToLowerInvariant();
        return string.Equals(fileName, stem + "." + language + ".srt", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, stem + "." + AiTag + "." + language + ".srt", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, stem + "." + SyncedTag + "." + language + ".srt", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, stem + "." + NosyncTag + "." + language + ".srt", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when <paramref name="fileName"/> already satisfies
    /// <paramref name="iso2"/> for <paramref name="stem"/>, whether this library
    /// produced it or Jellyfin saved it. This is the "do not run again / do not
    /// overwrite" predicate, and is intentionally wider than
    /// <see cref="IsLibraryOutput"/>: it also accepts the 3-letter form and
    /// Jellyfin's flag/index suffixes (<c>.forced</c>, <c>.0</c>, ...).
    /// </summary>
    public static bool OccupiesLanguage(string? fileName, string stem, string iso2)
    {
        if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(stem) || !LanguageCodes.IsIso2(iso2))
        {
            return false;
        }

        var name = fileName;
        var dot = name.LastIndexOf('.');
        if (dot <= 0 || !string.Equals(name[(dot + 1)..], "srt", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        name = name[..dot];
        if (!name.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Everything after "<stem>." - one or more dot-separated tokens.
        var tokens = name[(stem.Length + 1)..]
            .Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);

        if (tokens.Length == 0)
        {
            return false;
        }

        var language = iso2.ToLowerInvariant();
        var iso3 = LanguageCodes.ToIso3(language);

        // Find all positions where the language (2 or 3 letter) appears.
        var languagePositions = new List<int>();
        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (string.Equals(token, language, StringComparison.OrdinalIgnoreCase) ||
                (iso3 is not null && string.Equals(token, iso3, StringComparison.OrdinalIgnoreCase)))
            {
                languagePositions.Add(i);
            }
        }

        if (languagePositions.Count == 0)
        {
            return false;
        }

        // For each language position, check if it's in a valid position.
        // Valid: language is first token, OR preceded by a marker (AI/synced/nosync).
        // Invalid: language is preceded ONLY by HostFlags (forced, hi, etc.) - this
        // is the "flag before language" pattern which is NOT Jellyfin's naming.
        foreach (var pos in languagePositions)
        {
            if (pos == 0)
            {
                // Language is first token - valid (our library or Jellyfin plain)
                return true;
            }

            // Check tokens before the language.
            bool hasMarkerBefore = false;
            bool hasOnlyHostFlagsBefore = true;

            for (int i = 0; i < pos; i++)
            {
                var token = tokens[i];
                if (IsMarker(token))
                {
                    hasMarkerBefore = true;
                    hasOnlyHostFlagsBefore = false;
                    break;
                }
                else if (HostFlags.Contains(token, StringComparer.OrdinalIgnoreCase))
                {
                    // HostFlag - continue checking earlier tokens
                }
                else
                {
                    // Neither marker nor HostFlag (e.g., episode number not in stem)
                    hasOnlyHostFlagsBefore = false;
                }
            }

            if (hasMarkerBefore || !hasOnlyHostFlagsBefore)
            {
                // Valid: marker before language, or something other than HostFlags before
                return true;
            }

            // Invalid: only HostFlags before this language position.
            // Continue checking other language positions (if any).
        }

        // All language positions were preceded only by HostFlags.
        return false;
    }

    /// <summary>
    /// Splits a subtitle file name into its base (metadata/language suffixes
    /// removed), its markers in order, and its language. Mirrors
    /// <c>_subtitle_base</c> and <c>subtitle_language</c> in
    /// <c>core/paths.py</c>.
    /// </summary>
    public static (string Base, IReadOnlyList<string> Tags, string Language) Parse(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return (string.Empty, Array.Empty<string>(), string.Empty);
        }

        var name = Path.GetFileName(fileName);
        var dot = name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;

        // _subtitle_base: peel trailing language / marker tokens repeatedly.
        // Uses ToIso2 (accepts both 2- and 3-letter codes) to match Python's
        // normalize_language_code behavior.
        var parts = stem.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        var changed = false;
        while (parts.Count > 1)
        {
            var last = parts[^1];
            if (IsMarker(last) || LanguageCodes.ToIso2(last) is not null)
            {
                parts.RemoveAt(parts.Count - 1);
                changed = true;
            }
            else
            {
                break;
            }
        }

        var baseName = changed ? string.Join(".", parts) : stem;

        // subtitle_language: markers filtered out, then scan the last two
        // remaining tokens, accepting either the 2- or the 3-letter form.
        var tags = new List<string>();
        var tokens = new List<string>();
        foreach (var token in stem.Split(new[] { '.', '_', '-', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (IsMarker(token))
            {
                tags.Add(NormalizeMarker(token));
            }
            else
            {
                tokens.Add(token);
            }
        }

        var language = string.Empty;
        foreach (var token in tokens.Skip(Math.Max(0, tokens.Count - 2)).Reverse())
        {
            var iso2 = LanguageCodes.ToIso2(token);
            if (iso2 is not null)
            {
                language = iso2;
                break;
            }
        }

        return (baseName, tags, language);
    }

    /// <summary>
    /// The language encoded in a subtitle file name ("Show.S01E01.en.srt" ->
    /// "en"), or empty when the name carries no recognisable language. Mirrors
    /// <c>subtitle_language</c>: marker tokens are ignored, so
    /// "Show.AI.ar.srt" is "ar", never the phantom "ai".
    /// </summary>
    public static string? LanguageOf(string? fileName)
    {
        var language = Parse(fileName).Language;
        return string.IsNullOrEmpty(language) ? null : language;
    }

    /// <summary>True when <paramref name="token"/> is one of the AI/synced/nosync markers.</summary>
    public static bool IsMarker(string? token)
        => token is not null
            && (string.Equals(token, AiTag, StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, SyncedTag, StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, NosyncTag, StringComparison.OrdinalIgnoreCase));

    /// <summary>Canonical spelling of a marker token ("ai" -> "AI", "SYNCED" -> "synced").</summary>
    public static string NormalizeMarker(string token)
    {
        if (string.Equals(token, AiTag, StringComparison.OrdinalIgnoreCase))
        {
            return AiTag;
        }

        if (string.Equals(token, SyncedTag, StringComparison.OrdinalIgnoreCase))
        {
            return SyncedTag;
        }

        return NosyncTag;
    }

    /// <summary>
    /// Existing subtitle files in <paramref name="folder"/> that satisfy
    /// <paramref name="iso2"/> for <paramref name="stem"/>, plain name first,
    /// then AI, synced, nosync - the order <see cref="OutputNames"/> uses.
    /// Returns an empty list when the folder cannot be read.
    /// </summary>
    public static IReadOnlyList<string> FindOutputs(string folder, string stem, string iso2)
    {
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(stem) || !LanguageCodes.IsIso2(iso2))
        {
            return Array.Empty<string>();
        }

        string[] entries;
        try
        {
            entries = Directory.GetFiles(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }

        var found = new List<string>();
        foreach (var name in OutputNames(stem, iso2))
        {
            var hit = entries.FirstOrDefault(path =>
                string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase));
            if (hit is not null)
            {
                found.Add(hit);
            }
        }

        return found;
    }
}