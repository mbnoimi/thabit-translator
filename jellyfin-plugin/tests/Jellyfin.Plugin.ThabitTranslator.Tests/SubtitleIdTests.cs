using System;
using Jellyfin.Plugin.ThabitTranslator.Runtime;
using Xunit;

namespace Jellyfin.Plugin.ThabitTranslator.Tests;

public class SubtitleIdTests
{
    [Fact]
    public void EncodeThenDecode_RoundTrips()
    {
        var item = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
        var encoded = SubtitleId.EncodeLegacy("ar", item);

        var decoded = SubtitleId.Decode(encoded);

        Assert.NotNull(decoded);
        Assert.Equal("ar", decoded.Value.Iso2);
        Assert.Equal(item, decoded.Value.ItemId);
    }

    [Fact]
    public void EncodeLegacy_ProducesNoUnderscoreSoTheHostPrefixStaysParseable()
    {
        var encoded = SubtitleId.EncodeLegacy("en", Guid.NewGuid());

        Assert.DoesNotContain('_', encoded);
        Assert.StartsWith("srt-en-", encoded);
        Assert.Equal(32, encoded.Split('-')[^1].Length);
    }

    [Fact]
    public void Decode_StripsTheProviderHashJellyfinPrepends()
    {
        var item = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var ours = SubtitleId.EncodeLegacy("ar", item);
        var hostPrefixed = new string('a', 32) + "_" + ours;

        var decoded = SubtitleId.Decode(hostPrefixed);

        Assert.NotNull(decoded);
        Assert.Equal(item, decoded.Value.ItemId);
    }

    [Fact]
    public void Decode_ReturnsNullForIdsThatAreNotOurs()
    {
        Assert.Null(SubtitleId.Decode(null));
        Assert.Null(SubtitleId.Decode(string.Empty));
        Assert.Null(SubtitleId.Decode("opensubtitles-12345"));
        Assert.Null(SubtitleId.Decode("srt-arf-not-a-guid"));
        Assert.Null(SubtitleId.Decode("srt-abc-0123456789abcdef0123456789abcdef"));
        Assert.Null(SubtitleId.Decode(new string('a', 32) + "_junk"));
    }

    [Fact]
    public void EncodeLegacy_RejectsLanguagesThatAreNotTwoLetters()
    {
        Assert.Throws<ArgumentException>(() => SubtitleId.EncodeLegacy("ara", Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => SubtitleId.EncodeLegacy(string.Empty, Guid.NewGuid()));
    }

    // New format tests
    [Fact]
    public void EncodeNewFormat_RoundTrips()
    {
        var item = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
        var encoded = SubtitleId.Encode("ar", SubtitleId.ProviderOpenSubtitles, "file123", item);

        var decoded = SubtitleId.Decode(encoded);

        Assert.NotNull(decoded);
        Assert.Equal("ar", decoded.Value.Iso2);
        Assert.Equal(SubtitleId.ProviderOpenSubtitles, decoded.Value.Provider);
        Assert.Equal("file123", decoded.Value.SubtitleId);
        Assert.Equal(item, decoded.Value.ItemId);
    }

    [Fact]
    public void EncodeNewFormat_SanitizesSubtitleId()
    {
        var item = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
        var encoded = SubtitleId.Encode("ar", SubtitleId.ProviderOpenSubtitles, "file-id_with_underscores", item);

        Assert.DoesNotContain('-', encoded.Replace("srt-v1-ar-os-", "").Split('-')[0]);
        Assert.DoesNotContain('_', encoded);
    }

    [Fact]
    public void EncodeNewFormat_ProducesNoUnderscore()
    {
        var encoded = SubtitleId.Encode("en", SubtitleId.ProviderSubDL, "url123", Guid.NewGuid());

        Assert.DoesNotContain('_', encoded);
        Assert.StartsWith("srt-v1-en-", encoded);
    }

    [Fact]
    public void Decode_HandlesLegacyFormat()
    {
        var item = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
        var encoded = SubtitleId.EncodeLegacy("ar", item);
        var hostPrefixed = new string('a', 32) + "_" + encoded;

        var decoded = SubtitleId.Decode(hostPrefixed);

        Assert.NotNull(decoded);
        Assert.Equal("ar", decoded.Value.Iso2);
        Assert.Equal("auto", decoded.Value.Provider); // Legacy format returns "auto"
        Assert.Equal("auto", decoded.Value.SubtitleId); // Legacy format returns "auto"
        Assert.Equal(item, decoded.Value.ItemId);
    }

    [Fact]
    public void Decode_HandlesAllProviders()
    {
        var item = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");

        var encodedOs = SubtitleId.Encode("ar", SubtitleId.ProviderOpenSubtitles, "file123", item);
        var decodedOs = SubtitleId.Decode(encodedOs);
        Assert.Equal(SubtitleId.ProviderOpenSubtitles, decodedOs.Value.Provider);

        var encodedSd = SubtitleId.Encode("ar", SubtitleId.ProviderSubDL, "url456", item);
        var decodedSd = SubtitleId.Decode(encodedSd);
        Assert.Equal(SubtitleId.ProviderSubDL, decodedSd.Value.Provider);

        var encodedSs = SubtitleId.Encode("ar", SubtitleId.ProviderSubSource, "id789", item);
        var decodedSs = SubtitleId.Decode(encodedSs);
        Assert.Equal(SubtitleId.ProviderSubSource, decodedSs.Value.Provider);
    }

    [Fact]
    public void Encode_RejectsInvalidInputs()
    {
        var item = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => SubtitleId.Encode("ara", SubtitleId.ProviderOpenSubtitles, "id", item));
        Assert.Throws<ArgumentException>(() => SubtitleId.Encode(string.Empty, SubtitleId.ProviderOpenSubtitles, "id", item));
        Assert.Throws<ArgumentException>(() => SubtitleId.Encode("ar", string.Empty, "id", item));
        Assert.Throws<ArgumentException>(() => SubtitleId.Encode("ar", SubtitleId.ProviderOpenSubtitles, string.Empty, item));
    }
}
