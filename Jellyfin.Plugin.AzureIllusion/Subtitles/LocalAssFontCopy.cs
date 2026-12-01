using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.AzureIllusion.State;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.AzureIllusion.Subtitles;

internal sealed record LocalAssFontCopy(int Index, ManagedSubtitleDownload Record, byte[] Bytes)
{
    internal static async Task<LocalAssFontCopy?> VerifyAsync(MediaStream stream,
        IReadOnlyList<ManagedSubtitleDownload> records, CancellationToken token)
    {
        if (stream is not { IsExternal:true, Type:MediaStreamType.Subtitle, Index:>= 0 } ||
            !string.Equals(stream.Codec, "ass", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(stream.Path)) return null;
        var result = await LiveSubtitlePlayback.FindVerifiedAsync(records, stream.Path, token).ConfigureAwait(false);
        return result is { } item && string.Equals(item.Record.Format, "ass", StringComparison.OrdinalIgnoreCase)
            ? new(stream.Index, item.Record, item.Bytes) : null;
    }

    internal static string FileName(string videoPath, ManagedSubtitleDownload record)
    {
        const string generic = "napisy-z-czcionkami.ass";
        var stem = Path.GetFileNameWithoutExtension(videoPath);
        // Never shorten or alter an exact media stem and imply it will be picked up beside the video.
        if (string.IsNullOrWhiteSpace(stem) || stem.Any(ch => char.IsControl(ch) || "<>:\"/\\|?*".Contains(ch))) return generic;
        var language = AzureIllusionSubtitleProvider.ToThreeLetterIso(record.Language ?? "und");
        if (language.Length != 3 || !language.All(char.IsAsciiLetter)) language = "und";
        var releaseTag = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(record.ReleaseId)))[..12];
        var filename = $"{stem}.AzureIllusion-fonts-{releaseTag}.{language.ToLowerInvariant()}.ass";
        return Encoding.UTF8.GetByteCount(filename) <= 255 ? filename : generic;
    }
}
