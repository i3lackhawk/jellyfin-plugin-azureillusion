using Jellyfin.Plugin.AzureIllusion.Subtitles;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;

namespace Jellyfin.Plugin.AzureIllusion.Tests;

public sealed class ProviderTests
{
    [Fact]
    public void LibrarySelection_UsesDirectoryBoundaries()
    {
        Assert.True(AzureIllusionSubtitleProvider.IsSelectedLibrary(@"D:\Anime\Show\episode.mkv", [@"D:\Anime"]));
        Assert.False(AzureIllusionSubtitleProvider.IsSelectedLibrary(@"D:\Anime-old\Show\episode.mkv", [@"D:\Anime"]));
        Assert.True(AzureIllusionSubtitleProvider.IsSelectedLibrary(@"D:\Anywhere\episode.mkv", []));
    }

    [Fact]
    public void BuildMediaKey_PrefersNormalizedMediaPath()
    {
        var request = new SubtitleSearchRequest
        {
            ContentType = VideoContentType.Episode,
            MediaPath = @"D:\Anime\Seria\S01E00.mkv",
            SeriesName = "Seria",
            ParentIndexNumber = 1,
            IndexNumber = 0,
        };

        Assert.Equal("d:/anime/seria/s01e00.mkv", AzureIllusionSubtitleProvider.BuildMediaKey(request));
    }

    [Fact]
    public void BuildMediaKey_FallsBackToEpisodeIdentity()
    {
        var request = new SubtitleSearchRequest
        {
            ContentType = VideoContentType.Episode,
            SeriesName = "Fate",
            ParentIndexNumber = 1,
            IndexNumber = 0,
        };

        Assert.Equal("episode|fate|1|0", AzureIllusionSubtitleProvider.BuildMediaKey(request));
    }

    [Fact]
    public void RequestedLanguages_UsesOnlyConfiguredVariantForJellyfinLanguage()
    {
        var request = new SubtitleSearchRequest
        {
            ContentType = VideoContentType.Episode,
            Language = "pol",
        };

        var result = AzureIllusionSubtitleProvider.ResolveRequestedLanguages(request, ["pl", "pl2", "en"]);

        Assert.Equal(["pl", "pl2"], result);
    }

    [Fact]
    public void SeasonFallback_RequiresResultsFromAtMostOneSeason()
    {
        Assert.False(AzureIllusionSubtitleProvider.CanUseSeasonFallback([]));
        Assert.True(AzureIllusionSubtitleProvider.CanUseSeasonFallback([Release("a", 3), Release("b", 3)]));
        Assert.False(AzureIllusionSubtitleProvider.CanUseSeasonFallback([Release("a", 1), Release("b", 3)]));
    }

    [Theory]
    [InlineData("pl", "Frixy", "pol.Frixy")]
    [InlineData("pl", "Demo Subs", "pol.Demo-Subs")]
    [InlineData("pl", null, "pol.Inne")]
    [InlineData("pl", "Grupa / Test", "pol.Grupa-Test")]
    public void StoredLanguage_IncludesSafeGroupName(string language, string? group, string expected)
    {
        Assert.Equal(expected, AzureIllusionSubtitleProvider.BuildStoredLanguage(language, group));
    }
    [Fact]
    public void DiagnosticLogging_IsDisabledByDefault()
    {
        Assert.False(new Configuration.PluginConfiguration().EnableDiagnosticLogging);
        Assert.Empty(new Configuration.PluginConfiguration().IgnoredGroupSlugs);
        Assert.Empty(new Configuration.PluginConfiguration().PriorityGroupSlugs);
        Assert.Equal(512, new Configuration.PluginConfiguration().MinimumFreeSpaceMegabytes);
        Assert.True(new Configuration.PluginConfiguration().KeepPreviousSubtitleBackup);
    }

    [Fact]
    public void DiagnosticRequestPath_DropsQueryParametersAndSecrets()
    {
        var uri = new Uri("https://subs.example/api/public/v1/subtitles/search?q=One%20Piece&apiKey=secret");
        var value = Api.AzureIllusionApiClient.DiagnosticRequestPath(uri);

        Assert.Equal("/api/public/v1/subtitles/search", value);
        Assert.DoesNotContain("secret", value, StringComparison.Ordinal);
        Assert.DoesNotContain("?", value, StringComparison.Ordinal);
    }

    [Fact]
    public void Editions_FilterByKnownFamilyAndNeverMixKaraokeIntoStandardResults()
    {
        var web = Release("web", 1) with { ReleaseVariants = [new("WEB", "1080p")] };
        var bd = Release("bd", 1) with { ReleaseVariants = [new("BD", "720p"), new("WEB", "1080p")] };
        var karaoke = bd with { Id = "karaoke", EditionFeatures = new("KARAOKE_ONLY") };
        var legacy = Release("legacy", 1);
        Assert.Equal(["bd"], AzureIllusionSubtitleProvider.FilterEditions([web, bd, karaoke, legacy], [], "BD").Select(x => x.Id));
        Assert.Equal(["web", "bd", "legacy", "karaoke"], AzureIllusionSubtitleProvider
            .FilterEditions([web, bd, karaoke, legacy], [karaoke, karaoke, web], null).Select(x => x.Id));
        Assert.Contains("BD / WEB", AzureIllusionSubtitleProvider.BuildDisplayName(bd));
        Assert.Contains("720p", AzureIllusionSubtitleProvider.BuildDisplayName(bd));
        Assert.Contains("tylko karaoke", AzureIllusionSubtitleProvider.BuildDisplayName(karaoke));
        Assert.DoesNotContain("BD", AzureIllusionSubtitleProvider.BuildDisplayName(legacy));
    }

    [Fact]
    public void FontLookup_OnlyAdvertisedForManualAssResults()
    {
        var ass = Release("ass-id", 1);
        Assert.Contains("ass-id", AzureIllusionSubtitleProvider.BuildComment(ass, true));
        Assert.DoesNotContain("ass-id", AzureIllusionSubtitleProvider.BuildComment(ass, false));
        Assert.DoesNotContain("ass-id", AzureIllusionSubtitleProvider.BuildComment(ass with { Format = "SRT" }, true));
    }

    [Theory]
    [InlineData(@"D:\Private\Anime\[Judas] Show - 01.mkv", "[Judas] Show - 01.mkv")]
    [InlineData("/mnt/private/Show - 01.mkv", "Show - 01.mkv")]
    [InlineData("https://example.invalid/video.mkv?token=abc", null)]
    [InlineData("/mnt/private/video.mkv?token=abc", null)]
    public void VideoEditionQuery_UsesOnlySafeLocalBasename(string path, string? expected)
        => Assert.Equal(expected, AzureIllusionSubtitleProvider.VideoFilenameForApi(path));

    [Fact]
    public void VideoEditions_PreferStrongAndNeverClaimTimingIsVerified()
    {
        var strong = Release("correct", 1) with { VideoMatch = new("STRONG", 100), Translator = "Tłumacz" };
        var hint = Release("weak", 1) with { VideoMatch = new("HINT", 100) };
        var conflict = Release("other", 1) with { VideoMatch = new("CONFLICT", 55) };
        var none = Release("none", 1) with { VideoMatch = new("NONE", 0) };
        Assert.Equal(["correct", "weak", "none", "other"],
            AzureIllusionSubtitleProvider.OrderVideoEditions([conflict, hint, none, strong]).Select(r => r.Id));
        Assert.Contains("czas niezweryfikowany", AzureIllusionSubtitleProvider.BuildComment(strong, true));
        Assert.Contains("wybór tylko ręczny", AzureIllusionSubtitleProvider.BuildComment(conflict, true));
    }

    private static Api.SubtitleRelease Release(string id, double season)
    {
        return new Api.SubtitleRelease(
            id,
            1,
            new Api.SubtitleSeason(season, $"Sezon {season}", null),
            new Api.SubtitleEpisode(1, "1", "EPISODE", 1, null),
            null,
            "PL",
            "ASS",
            $"{id}.ass",
            10,
            null,
            "1",
            false,
            false,
            new Api.SubtitleRating(0, 0, 0, 0, 0),
            0,
            DateTimeOffset.UtcNow,
            $"https://example.invalid/{id}");
    }
}
