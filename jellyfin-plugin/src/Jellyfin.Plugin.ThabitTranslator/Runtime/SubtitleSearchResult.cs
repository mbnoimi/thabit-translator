using System;

namespace Jellyfin.Plugin.ThabitTranslator.Runtime;

/// <summary>
/// Represents a subtitle search result from a provider.
/// Mirrors the Python <c>SubtitleSearchResult</c> dataclass.
/// </summary>
public sealed class SubtitleSearchResult
{
    /// <summary>Provider name: "opensubtitles", "subdl", or "subsource".</summary>
    public string Provider { get; init; } = string.Empty;

    /// <summary>Provider-specific subtitle identifier (file_id for OpenSubtitles, URL for SubDL, subtitleId for SubSource).</summary>
    public string SubtitleId { get; init; } = string.Empty;

    /// <summary>ISO-639-1 language code.</summary>
    public string Language { get; init; } = string.Empty;

    /// <summary>Release name or filename.</summary>
    public string Release { get; init; } = string.Empty;

    /// <summary>User rating (0-10).</summary>
    public float Rating { get; init; }

    /// <summary>Number of downloads.</summary>
    public int DownloadCount { get; init; }

    /// <summary>Frame rate (e.g., "23.976").</summary>
    public string Fps { get; init; } = string.Empty;

    /// <summary>True if subtitle is for hearing impaired (HI/SDH).</summary>
    public bool HearingImpaired { get; init; }

    /// <summary>True if from a trusted source.</summary>
    public bool FromTrusted { get; init; }

    /// <summary>True if machine translated.</summary>
    public bool MachineTranslated { get; init; }

    /// <summary>Upload date (ISO 8601) if available.</summary>
    public string? UploadDate { get; init; }
}