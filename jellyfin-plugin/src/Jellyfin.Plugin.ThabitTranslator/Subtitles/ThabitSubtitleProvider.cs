using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.ThabitTranslator.Runtime;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ThabitTranslator.Subtitles;

/// <summary>
/// Jellyfin's per-item subtitle menu entry.
///
/// <see cref="Search"/> returns available subtitle options from providers for user selection.
/// <see cref="GetSubtitles"/> downloads the selected subtitle.
/// </summary>
public sealed class ThabitSubtitleProvider : ISubtitleProvider
{
    /// <summary>
    /// Must stay byte-identical between Search and GetSubtitles: the host derives
    /// its lookup key from md5(Name.ToLowerInvariant()).
    /// </summary>
    public const string ProviderName = "Thabit Translator";

    private readonly ILogger<ThabitSubtitleProvider> _logger;
    private readonly ILibraryManager _libraryManager;
    private readonly ThabitJobQueue _queue;

    public ThabitSubtitleProvider(
        ILogger<ThabitSubtitleProvider> logger,
        ILibraryManager libraryManager,
        ThabitJobQueue queue)
    {
        _logger = logger;
        _libraryManager = libraryManager;
        _queue = queue;
    }

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <inheritdoc />
    public IEnumerable<VideoContentType> SupportedMediaTypes { get; } = new[]
    {
        VideoContentType.Movie,
        VideoContentType.Episode
    };

    /// <inheritdoc />
    public Task<IEnumerable<RemoteSubtitleInfo>> Search(SubtitleSearchRequest request, CancellationToken cancellationToken)
    {
        if (request.DisabledSubtitleFetchers.Contains(Name, StringComparer.OrdinalIgnoreCase))
        {
            return Task.FromResult(Enumerable.Empty<RemoteSubtitleInfo>());
        }

        // Jellyfin's built-in "Download missing subtitles" scheduled task calls Search
        // with IsAutomated=true and NO specific language (expects all configured langs).
        // TV clients during playback (Android TV, Wholphin, etc.) ALSO use IsAutomated=true
        // but WITH a specific language (the current audio/subtitle track). They may send
        // the language via TwoLetterISOLanguageName, ThreeLetterISOLanguageName, or Language.
        // We must allow these so Thabit appears in the TV playback subtitle provider dropdown.
        var hasSpecificLanguage = !string.IsNullOrEmpty(request.TwoLetterISOLanguageName)
                               || !string.IsNullOrEmpty(request.ThreeLetterISOLanguageName)
                               || !string.IsNullOrEmpty(request.Language);
        if (request.IsAutomated && !hasSpecificLanguage)
        {
            _logger.LogDebug("Ignoring automated subtitle search (no specific language) for {Path}", request.MediaPath);
            return Task.FromResult(Enumerable.Empty<RemoteSubtitleInfo>());
        }

        if (string.IsNullOrEmpty(request.MediaPath))
        {
            return Task.FromResult(Enumerable.Empty<RemoteSubtitleInfo>());
        }

        var languages = ResolveLanguages(request);
        if (languages.Count == 0)
        {
            return Task.FromResult(Enumerable.Empty<RemoteSubtitleInfo>());
        }

        var item = _libraryManager.FindByPath(request.MediaPath, false);
        if (item is not Video video)
        {
            _logger.LogDebug("No library item for {Path}", request.MediaPath);
            return Task.FromResult(Enumerable.Empty<RemoteSubtitleInfo>());
        }

        var plugin = Plugin.Instance
            ?? throw new InvalidOperationException("The plugin is not loaded.");

        // For each missing language, search for available subtitles from providers
        var results = new List<RemoteSubtitleInfo>();
        foreach (var lang in languages)
        {
            if (ExistingSubtitle(video, lang) is not null)
            {
                _logger.LogDebug("Language {Lang} already exists for {Path}, skipping", lang, request.MediaPath);
                continue;
            }

            var searchResults = SearchProviders(plugin, video.Path, lang, plugin.Configuration);
            foreach (var sr in searchResults)
            {
                var iso3 = LanguageCodes.DisplayThreeLetter(lang);
                var providerDisplay = GetProviderDisplayName(sr.Provider);
                
                // Build a descriptive name showing release, rating, etc.
                var nameParts = new List<string> { $"{ProviderName} ({iso3})" };
                if (!string.IsNullOrEmpty(sr.Release) && sr.Release != "Unknown release")
                {
                    nameParts.Add(sr.Release);
                }
                if (sr.Rating > 0)
                {
                    nameParts.Add($"★ {sr.Rating:F1}");
                }
                if (sr.DownloadCount > 0)
                {
                    nameParts.Add($"↓ {sr.DownloadCount}");
                }
                if (sr.HearingImpaired)
                {
                    nameParts.Add("[HI]");
                }
                if (sr.MachineTranslated)
                {
                    nameParts.Add("[MT]");
                }
                if (sr.FromTrusted)
                {
                    nameParts.Add("[Trusted]");
                }

                var encodedId = SubtitleId.Encode(lang, sr.Provider, sr.SubtitleId, video.Id);
                
                results.Add(new RemoteSubtitleInfo
                {
                    Id = encodedId,
                    ProviderName = ProviderName,
                    Name = string.Join(" | ", nameParts),
                    ThreeLetterISOLanguageName = iso3,
                    Format = "srt",
                    Author = providerDisplay,
                    Comment = $"Provider: {providerDisplay} | {sr.Fps} FPS",
                    DateCreated = DateTime.UtcNow
                });
            }

            // If no provider results, still offer the auto-pipeline option
            if (!searchResults.Any())
            {
                var iso3 = LanguageCodes.DisplayThreeLetter(lang);
                results.Add(new RemoteSubtitleInfo
                {
                    Id = SubtitleId.EncodeLegacy(lang, video.Id),
                    ProviderName = ProviderName,
                    Name = $"{ProviderName} ({iso3}) - auto (download, extract, transcribe, translate)",
                    ThreeLetterISOLanguageName = iso3,
                    Format = "srt",
                    Author = ProviderName,
                    Comment = "Runs the full ThabitTranslator pipeline automatically.",
                    DateCreated = DateTime.UtcNow
                });
            }
        }

        _logger.LogInformation("Returning {Count} subtitle options for {Path}", results.Count, request.MediaPath);
        return Task.FromResult<IEnumerable<RemoteSubtitleInfo>>(results);
    }

    private List<SubtitleSearchResult> SearchProviders(Plugin plugin, string videoPath, string language, PluginConfiguration config)
    {
        try
        {
            var python = PythonRuntime.Resolve(config);
            if (string.IsNullOrEmpty(python.Path))
            {
                _logger.LogWarning("Python runtime not available for subtitle search");
                return new List<SubtitleSearchResult>();
            }

            var libraryPath = LibraryBundle.LibraryPath(plugin);
            var scriptPath = Path.Combine(libraryPath, LibraryBundle.EntryScript);
            var configPath = plugin.EnsureLibraryConfig();

            var arguments = new List<string>
            {
                scriptPath,
                "search",
                videoPath,
                "-t", language,
                "-c", configPath,
                "--json"
            };

            // Pass enabled providers to CLI search
            var enabledProviders = config.EnabledProviders?.Trim();
            if (!string.IsNullOrEmpty(enabledProviders))
            {
                arguments.Add("-p");
                arguments.Add(enabledProviders);
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = python.Path,
                Arguments = string.Join(" ", arguments.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = libraryPath,
            };

            // Set up environment for the CLI
            startInfo.Environment["PYTHONPATH"] = libraryPath;
            startInfo.Environment["THABIT_CONFIG"] = configPath;

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                _logger.LogWarning("Failed to start Python search process");
                return new List<SubtitleSearchResult>();
            }

            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit(30000); // 30 second timeout

            if (process.ExitCode != 0)
            {
                _logger.LogDebug("CLI search exited with code {Code}: {Error}", process.ExitCode, error);
                return new List<SubtitleSearchResult>();
            }

            if (string.IsNullOrWhiteSpace(output))
            {
                return new List<SubtitleSearchResult>();
            }

            var results = JsonSerializer.Deserialize<List<JsonElement>>(output);
            if (results is null)
            {
                return new List<SubtitleSearchResult>();
            }

            var searchResults = new List<SubtitleSearchResult>();
            foreach (var r in results)
            {
                var providerName = r.GetProperty("provider").GetString() ?? string.Empty;
                var providerCode = MapProviderName(providerName);
                searchResults.Add(new SubtitleSearchResult
                {
                    Provider = providerCode,
                    SubtitleId = r.GetProperty("subtitle_id").GetString() ?? string.Empty,
                    Language = r.GetProperty("language").GetString() ?? string.Empty,
                    Release = r.GetProperty("release").GetString() ?? string.Empty,
                    Rating = r.GetProperty("rating").GetSingle(),
                    DownloadCount = r.GetProperty("downloads").GetInt32(),
                    Fps = r.GetProperty("fps").GetString() ?? string.Empty,
                    HearingImpaired = r.GetProperty("hearing_impaired").GetBoolean(),
                    FromTrusted = r.GetProperty("trusted").GetBoolean(),
                    MachineTranslated = r.GetProperty("machine_translated").GetBoolean(),
                    UploadDate = r.GetProperty("upload_date").GetString(),
                });
            }

            _logger.LogInformation("Found {Count} subtitle options from providers for {Video}", searchResults.Count, videoPath);
            return searchResults;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to search for subtitles via CLI");
            return new List<SubtitleSearchResult>();
        }
    }

    /// <inheritdoc />
    public async Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
    {
        var decoded = SubtitleId.Decode(id)
            ?? throw new ArgumentException("Unrecognized subtitle id.", nameof(id));

        var video = _libraryManager.GetItemById<Video>(decoded.ItemId)
            ?? throw new InvalidOperationException($"Item {decoded.ItemId} no longer exists.");

        if (string.IsNullOrEmpty(video.Path) || !File.Exists(video.Path))
        {
            throw new FileNotFoundException("The video file is missing.", video.Path);
        }

        var plugin = Plugin.Instance
            ?? throw new InvalidOperationException("The plugin is not loaded.");

        // The host would save <stem>.<lang>.0.srt over the file that is already there.
        var existing = ExistingSubtitle(video, decoded.Iso2);
        if (existing is not null)
        {
            throw new InvalidOperationException(
                $"A {decoded.Iso2} subtitle already exists at {existing}. Delete it first if you want a new one.");
        }

        var job = new ThabitJob
        {
            ItemId = video.Id,
            VideoPath = video.Path,
            TargetLang = decoded.Iso2,
            SourceLang = LanguageCodes.ToIso2(plugin.Configuration.SourceLanguage) ?? "en",
            SttPolicy = NormalizeSttPolicy(plugin.Configuration.SttPolicy),
            Force = true,
            Staging = true,
            UseFfsubsync = plugin.Configuration.UseFfsubsync,
            Provider = decoded.Provider,
            SubtitleId = decoded.SubtitleId
        };

        _logger.LogInformation("Producing {Language} subtitles for {Path} (provider: {Provider}, subtitleId: {SubtitleId})", 
            decoded.Iso2, video.Path, decoded.Provider, decoded.SubtitleId);

        var progress = new LoggerProgress(_logger, video.Path);
        var result = await _queue.EnqueueAsync(job, progress, cancellationToken).ConfigureAwait(false);

        if (!result.Ok || result.Bytes is null)
        {
            throw new InvalidOperationException(result.Reason ?? "ThabitTranslator did not produce a subtitle.");
        }

        _logger.LogInformation("Collected {Bytes} bytes for {Video}", result.Bytes.Length, video.Name);

        // Schedule cleanup of Jellyfin's duplicate file (.ar.srt) after it saves the stream.
        // Jellyfin saves the returned stream as <stem>.<lang>.srt, but we already promoted
        // the correctly-named file (<stem>.AI.<lang>.srt) from staging. This background
        // task removes the duplicate to match CLI behavior.
        var videoFolder = Path.GetDirectoryName(video.Path);
        var videoStem = Path.GetFileNameWithoutExtension(video.Path);
        var jellyfinDuplicatePath = Path.Combine(videoFolder!, $"{videoStem}.{decoded.Iso2}.srt");
        var correctPath = Path.Combine(videoFolder!, $"{videoStem}.AI.{decoded.Iso2}.srt");
        
        _ = Task.Run(async () =>
        {
            try
            {
                // Wait for Jellyfin to finish writing the duplicate (max 10 seconds)
                for (int i = 0; i < 100; i++)
                {
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                    if (File.Exists(jellyfinDuplicatePath))
                    {
                        // Verify our correct file exists (promoted from staging)
                        if (File.Exists(correctPath))
                        {
                            File.Delete(jellyfinDuplicatePath);
                            _logger.LogInformation("Removed Jellyfin duplicate subtitle: {Path}", jellyfinDuplicatePath);
                        }
                        break;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to clean up Jellyfin duplicate subtitle");
            }
        }, cancellationToken);

        return new SubtitleResponse
        {
            // Two letters, so the host saves <stem>.<ar>.srt exactly like the library does.
            Language = decoded.Iso2,
            Format = "srt",
            IsForced = false,
            IsHearingImpaired = false,
            Stream = new MemoryStream(result.Bytes, writable: false)
        };
    }

    /// <summary>
    /// Where the host would save this language, when that file already exists. Both
    /// destinations are checked - the media folder (SaveSubtitlesWithMedia) and the
    /// item's metadata folder - because a hit in either one turns a second download
    /// into <c>&lt;stem&gt;.&lt;lang&gt;.0.srt</c>, and because this project's output
    /// name (<c>&lt;stem&gt;.&lt;lang&gt;.srt</c>) must never be clobbered by a run
    /// nobody asked for.
    ///
    /// The media-folder scan uses <see cref="SubtitleNaming.OccupiesLanguage"/>, so
    /// the four marker names (plain, AI, synced, nosync) plus Jellyfin's own flag
    /// and index suffixes all count as already-satisfied. Mirrors
    /// <see cref="ThabitScheduledTask.HasSubtitle"/>.
    /// </summary>
    private string? ExistingSubtitle(Video video, string iso2)
    {
        var stem = Path.GetFileNameWithoutExtension(video.Path ?? string.Empty);
        if (string.IsNullOrEmpty(stem))
        {
            return null;
        }

        var folder = video.ContainingFolderPath;
        if (!string.IsNullOrEmpty(folder))
        {
            try
            {
                foreach (var entry in Directory.EnumerateFiles(folder))
                {
                    var name = Path.GetFileName(entry);
                    if (SubtitleNaming.OccupiesLanguage(name, stem, iso2))
                    {
                        return entry;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not scan media folder {Folder} for existing subtitles", folder);
            }
        }

        var metadata = Path.Combine(video.GetInternalMetadataPath(), stem + "." + iso2 + ".srt");
        return File.Exists(metadata) ? metadata : null;
    }

    private static IReadOnlyList<string> ResolveLanguages(SubtitleSearchRequest request)
    {
        // The dialog always carries a language; fall back to what the user configured.
        // TV clients may send language via TwoLetterISOLanguageName, ThreeLetterISOLanguageName, or Language.
        var requested = LanguageCodes.ToIso2(request.TwoLetterISOLanguageName)
                     ?? LanguageCodes.ToIso2(request.ThreeLetterISOLanguageName)
                     ?? LanguageCodes.ToIso2(request.Language);
        if (requested is not null)
        {
            return new[] { requested };
        }

        var configured = LanguageCodes.ParseList(Plugin.Instance?.Configuration.TargetLanguages);
        return configured;
    }

    private static string NormalizeSttPolicy(string? policy)
        => policy?.Trim().ToLowerInvariant() switch
        {
            "yes" => "yes",
            "ask" => "ask",
            _ => "no"
        };

    private static string GetProviderDisplayName(string provider)
    {
        return provider.ToLowerInvariant() switch
        {
            "opensubtitles" => "OpenSubtitles",
            "subdl" => "SubDL",
            "subsource" => "SubSource",
            _ => provider
        };
    }

    private static string MapProviderName(string providerName)
    {
        return providerName.ToLowerInvariant() switch
        {
            "opensubtitles" => SubtitleId.ProviderOpenSubtitles,
            "subdl" => SubtitleId.ProviderSubDL,
            "subsource" => SubtitleId.ProviderSubSource,
            _ => providerName
        };
    }

    private sealed class LoggerProgress : IProgress<double>
    {
        private readonly ILogger _logger;
        private readonly string _path;
        private int _lastBucket = -1;

        public LoggerProgress(ILogger logger, string path)
        {
            _logger = logger;
            _path = path;
        }

        public void Report(double value)
        {
            var bucket = (int)Math.Clamp(value * 10, 0, 10);
            if (bucket == _lastBucket)
            {
                return;
            }

            _lastBucket = bucket;
            _logger.LogInformation("ThabitTranslator {Percent}% for {Path}", bucket * 10, _path);
        }
    }
}
