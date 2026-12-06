using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Plugin.ThabitTranslator.Runtime;
using Xunit;

namespace Jellyfin.Plugin.ThabitTranslator.Tests;

/// <summary>
/// Pins the subtitle filename grammar to <c>core/paths.py</c>. Every case here
/// mirrors a behaviour of <c>format_output_path</c>, <c>_subtitle_base</c> or
/// <c>subtitle_language</c> in <c>src/core/thabit_translator/core/paths.py</c>;
/// when that Python file changes, these expectations must change with it.
/// </summary>
public class SubtitleNamingTests
{
    private const string Stem = "Show - S01E03";

    [Fact]
    public void OutputNames_MatchesTheFourProducers()
    {
        var names = SubtitleNaming.OutputNames(Stem, "ar");

        Assert.Equal(
            new[]
            {
                "Show - S01E03.ar.srt",
                "Show - S01E03.AI.ar.srt",
                "Show - S01E03.synced.ar.srt",
                "Show - S01E03.nosync.ar.srt"
            },
            names);
    }

    [Fact]
    public void OutputNames_RejectsUnknownLanguagesAndEmptyStems()
    {
        Assert.Throws<ArgumentException>(() => SubtitleNaming.OutputNames(Stem, "ara"));
        Assert.Throws<ArgumentException>(() => SubtitleNaming.OutputNames(Stem, "zz"));
        Assert.Throws<ArgumentException>(() => SubtitleNaming.OutputNames(string.Empty, "ar"));
    }

    [Theory]
    [InlineData("Show - S01E03.ar.srt", true)]
    [InlineData("Show - S01E03.AI.ar.srt", true)]
    [InlineData("Show - S01E03.synced.ar.srt", true)]
    [InlineData("Show - S01E03.nosync.ar.srt", true)]
    [InlineData("Show - S01E03.ara.srt", false)]      // Jellyfin's 3-letter form
    [InlineData("Show - S01E03.ar.forced.srt", false)]
    [InlineData("Show - S01E03.ar.0.srt", false)]
    [InlineData("Show - S01E03.en.srt", false)]
    [InlineData("Other.ar.srt", false)]
    [InlineData("Show - S01E03.srt", false)]
    public void IsLibraryOutput_AcceptsOnlyTheFourNames(string fileName, bool expected)
    {
        Assert.Equal(expected, SubtitleNaming.IsLibraryOutput(fileName, Stem, "ar"));
    }

    [Theory]
    [InlineData("Show - S01E03.ar.srt", true)]
    [InlineData("Show - S01E03.AI.ar.srt", true)]
    [InlineData("Show - S01E03.synced.ar.srt", true)]
    [InlineData("Show - S01E03.nosync.ar.srt", true)]
    [InlineData("Show - S01E03.ara.srt", true)]        // 3-letter form
    [InlineData("Show - S01E03.ar.forced.srt", true)]  // Jellyfin flag
    [InlineData("Show - S01E03.ar.hi.srt", true)]
    [InlineData("Show - S01E03.ar.0.srt", true)]       // Jellyfin collision index
    [InlineData("Show - S01E03.ar.1.srt", true)]
    [InlineData("Show - S01E03.en.srt", false)]
    [InlineData("Show - S01E03.srt", false)]
    [InlineData("Show - S01E03.forced.ar.srt", false)] // flag before the language
    public void OccupiesLanguage_IsTheSupersetUsedForDedup(string fileName, bool expected)
    {
        Assert.Equal(expected, SubtitleNaming.OccupiesLanguage(fileName, Stem, "ar"));
    }

    [Theory]
    [InlineData("Show.AI.ar.srt", "Show", "ar")]
    [InlineData("Show.synced.ar.srt", "Show", "ar")]
    [InlineData("Show.nosync.ar.srt", "Show", "ar")]
    [InlineData("Show.ar.srt", "Show", "ar")]
    [InlineData("Show.ara.srt", "Show", "ar")]
    [InlineData("Show.en.srt", "Show", "en")]
    [InlineData("Show.srt", "Show", "")]
    public void Parse_StripsMarkersAndFindsTheLanguage(string fileName, string expectedBase, string expectedLanguage)
    {
        var (baseName, _, language) = SubtitleNaming.Parse(fileName);

        Assert.Equal(expectedBase, baseName);
        Assert.Equal(expectedLanguage, language);
    }

    [Fact]
    public void Parse_ReportsMarkersInOrder()
    {
        var (_, tags, language) = SubtitleNaming.Parse("Show.AI.synced.ar.srt");

        Assert.Equal(new[] { "AI", "synced" }, tags);
        Assert.Equal("ar", language);
    }

    [Theory]
    [InlineData("Show.AI.ar.srt", "ar")]
    [InlineData("Show.ai.ar.srt", "ar")]     // marker, not a language
    [InlineData("Show.AI.srt", null)]        // never the phantom "ai"
    [InlineData("Show.synced.srt", null)]
    [InlineData("Show.en.srt", "en")]
    [InlineData("Show.srt", null)]
    [InlineData("Show.ara.srt", "ar")]
    public void LanguageOf_IgnoresMarkerTokens(string fileName, string? expected)
    {
        Assert.Equal(expected, SubtitleNaming.LanguageOf(fileName));
    }

    [Theory]
    [InlineData("AI", true)]
    [InlineData("ai", true)]
    [InlineData("synced", true)]
    [InlineData("SYNCED", true)]
    [InlineData("nosync", true)]
    [InlineData("ar", false)]
    [InlineData("forced", false)]
    [InlineData(null, false)]
    public void IsMarker_RecognisesOnlyTheThreeMarkers(string? token, bool expected)
    {
        Assert.Equal(expected, SubtitleNaming.IsMarker(token));
    }

    [Fact]
    public void FindOutputs_ReturnsExistingFilesPlainFirst()
    {
        var folder = Path.Combine(Path.GetTempPath(), "thabit-naming-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            // Only the AI and nosync variants exist on disk.
            File.WriteAllText(Path.Combine(folder, "Show.AI.ar.srt"), "x");
            File.WriteAllText(Path.Combine(folder, "Show.nosync.ar.srt"), "x");

            var found = SubtitleNaming.FindOutputs(folder, "Show", "ar");

            Assert.Equal(
                new[]
                {
                    Path.Combine(folder, "Show.AI.ar.srt"),
                    Path.Combine(folder, "Show.nosync.ar.srt")
                },
                found);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void FindOutputs_ReturnsEmptyForAnUnreadableFolder()
    {
        var missing = Path.Combine(Path.GetTempPath(), "thabit-naming-" + Guid.NewGuid().ToString("N"));

        Assert.Empty(SubtitleNaming.FindOutputs(missing, "Show", "ar"));
    }
}