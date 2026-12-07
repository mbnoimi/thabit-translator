using System;

namespace Jellyfin.Plugin.ThabitTranslator.Runtime;

/// <summary>
/// The id we put into <c>RemoteSubtitleInfo.Id</c> and read back in
/// <c>GetSubtitles</c>.
///
/// Jellyfin rewrites every search result id to
/// <c>md5(providerName.ToLowerInvariant()) + "_" + ourId</c> before it ever
/// reaches a client, and splits it back on the FIRST underscore
/// (<c>SubtitleManager.GetRemoteSubtitles</c>), so:
///   * our part may not start with an underscore and should stay underscore-free
///     so the host prefix never gets ambiguous;
///   * it must be short, URL safe and self describing.
///
/// Format (new, with provider and subtitle selection):
///   <c>srt-&lt;iso2&gt;-&lt;provider&gt;-&lt;subtitleId&gt;-&lt;32 hex digits of the item guid&gt;</c>
///
/// Format (legacy, backward compatible):
///   <c>srt-&lt;iso2&gt;-&lt;32 hex digits of the item guid&gt;</c>
///
/// Provider codes: os=OpenSubtitles, sd=SubDL, ss=SubSource
/// </summary>
public static class SubtitleId
{
    private const string Prefix = "srt-";
    private const string VersionPrefix = "srt-v1-";

    // Provider codes - must be short, no underscores
    public const string ProviderOpenSubtitles = "os";
    public const string ProviderSubDL = "sd";
    public const string ProviderSubSource = "ss";

    /// <summary>Encodes the language + provider + subtitle ID + item into a provider id.</summary>
    public static string Encode(string iso2, string provider, string subtitleId, Guid itemId)
    {
        if (string.IsNullOrWhiteSpace(iso2) || iso2.Length != 2 || !char.IsLetter(iso2[0]) || !char.IsLetter(iso2[1]))
        {
            throw new ArgumentException("Language must be a 2 letter ISO-639-1 code.", nameof(iso2));
        }

        if (string.IsNullOrWhiteSpace(provider))
        {
            throw new ArgumentException("Provider cannot be empty.", nameof(provider));
        }

        if (string.IsNullOrWhiteSpace(subtitleId))
        {
            throw new ArgumentException("Subtitle ID cannot be empty.", nameof(subtitleId));
        }

        // Sanitize subtitleId: remove any characters that could break parsing
        var safeSubtitleId = SanitizeSubtitleId(subtitleId);

        return VersionPrefix + iso2.ToLowerInvariant() + "-" + provider + "-" + safeSubtitleId + "-" + itemId.ToString("N");
    }

    /// <summary>
    /// Legacy encode for backward compatibility (used by scheduled task, etc.)
    /// </summary>
    public static string EncodeLegacy(string iso2, Guid itemId)
    {
        if (string.IsNullOrWhiteSpace(iso2) || iso2.Length != 2 || !char.IsLetter(iso2[0]) || !char.IsLetter(iso2[1]))
        {
            throw new ArgumentException("Language must be a 2 letter ISO-639-1 code.", nameof(iso2));
        }

        return Prefix + iso2.ToLowerInvariant() + "-" + itemId.ToString("N");
    }

    /// <summary>
    /// Decodes an id produced by <see cref="Encode"/> or <see cref="EncodeLegacy"/>,
    /// transparently stripping the provider hash Jellyfin prepends.
    /// Returns null when the id is not ours.
    /// </summary>
    public static (string Iso2, string Provider, string SubtitleId, Guid ItemId)? Decode(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        var own = StripHostPrefix(id);

        // Try new format first: srt-v1-<iso2>-<provider>-<subtitleId>-<guid>
        if (own.StartsWith(VersionPrefix, StringComparison.Ordinal))
        {
            var rest = own[VersionPrefix.Length..];
            // Find the last dash (before GUID)
            var lastDash = rest.LastIndexOf('-');
            if (lastDash == -1)
            {
                return null;
            }

            var guidText = rest[(lastDash + 1)..];
            if (guidText.Length != 32 || !Guid.TryParseExact(guidText, "N", out var itemId))
            {
                return null;
            }

            var beforeGuid = rest[..lastDash];
            // Split into iso2-provider-subtitleId
            var parts = beforeGuid.Split('-', 3);
            if (parts.Length != 3)
            {
                return null;
            }

            var iso2 = parts[0];
            var provider = parts[1];
            var subtitleId = parts[2];

            if (iso2.Length != 2 || !char.IsAsciiLetter(iso2[0]) || !char.IsAsciiLetter(iso2[1]))
            {
                return null;
            }

            return (iso2.ToLowerInvariant(), provider, subtitleId, itemId);
        }

        // Try legacy format: srt-<iso2>-<guid>
        if (own.StartsWith(Prefix, StringComparison.Ordinal))
        {
            var rest = own[Prefix.Length..];
            var separator = rest.LastIndexOf('-');
            if (separator != 2)
            {
                return null;
            }

            var iso2 = rest[..separator];
            if (iso2.Length != 2 || !char.IsAsciiLetter(iso2[0]) || !char.IsAsciiLetter(iso2[1]))
            {
                return null;
            }

            var guidText = rest[(separator + 1)..];
            if (guidText.Length != 32 || !Guid.TryParseExact(guidText, "N", out var itemId))
            {
                return null;
            }

            // Legacy format: no provider/subtitle info, use defaults
            return (iso2.ToLowerInvariant(), "auto", "auto", itemId);
        }

        return null;
    }

    /// <summary>
    /// Sanitizes a subtitle ID to be safe for encoding (no dashes, no underscores).
    /// </summary>
    private static string SanitizeSubtitleId(string id)
    {
        // Replace dashes and underscores with safe characters
        return id.Replace('-', '.').Replace('_', '.');
    }

    /// <summary>
    /// Removes the host's <c>md5hash_</c> provider prefix when present.
    /// </summary>
    public static string StripHostPrefix(string id)
    {
        // md5 hex (32 chars) + '_' is what SubtitleManager prepends.
        if (id.Length > 33 && id[32] == '_' && IsHex(id.AsSpan(0, 32)))
        {
            return id[33..];
        }

        return id;
    }

    private static bool IsHex(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
