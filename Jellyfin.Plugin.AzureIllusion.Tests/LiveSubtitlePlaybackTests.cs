using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.AzureIllusion.State;
using Jellyfin.Plugin.AzureIllusion.Subtitles;

namespace Jellyfin.Plugin.AzureIllusion.Tests;

public sealed class LiveSubtitlePlaybackTests
{
    [Fact]
    public async Task LivePlayback_OnlyReadsOneConfirmedTrackWithUnmodifiedBytes()
    {
        var dir = Directory.CreateTempSubdirectory("azure-live-subtitle-");
        try
        {
            var file = Path.Combine(dir.FullName, "track.srt");
            var bytes = Encoding.UTF8.GetBytes("1\n00:00:01,000 --> 00:00:02,000\nTekst testowy\n");
            await File.WriteAllBytesAsync(file, bytes);
            var record = new ManagedSubtitleDownload("media", "release", Convert.ToHexStringLower(SHA256.HashData(bytes)),
                DateTimeOffset.UtcNow, LocalPath: file, Format: "SRT");
            Assert.Null(await LiveSubtitlePlayback.FindVerifiedAsync([record with { Pending = true }], file, CancellationToken.None));
            Assert.Null(await LiveSubtitlePlayback.FindVerifiedAsync([record, record with { ReleaseId = "ambiguous" }], file, CancellationToken.None));
            var result = await LiveSubtitlePlayback.FindVerifiedAsync([record], file, CancellationToken.None);
            Assert.Equal(bytes, result?.Bytes);
            await File.WriteAllTextAsync(file, "changed by a user");
            Assert.Null(await LiveSubtitlePlayback.FindVerifiedAsync([record], file, CancellationToken.None));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task LiveFonts_NoNetworkUnlessAnExplicitHashIsApproved()
    {
        var record = new ManagedSubtitleDownload("media", "release", null, DateTimeOffset.UtcNow, Format: "ASS");
        Assert.Empty(await LiveSubtitlePlayback.FontsAsync(null!, record, "", CancellationToken.None));
        Assert.Empty(await LiveSubtitlePlayback.FontsAsync(null!, record, "not-a-hash", CancellationToken.None));
    }
}
