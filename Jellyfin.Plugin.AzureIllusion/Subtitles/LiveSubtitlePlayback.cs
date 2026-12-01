using System.Security.Cryptography;
using Jellyfin.Plugin.AzureIllusion.Api;
using Jellyfin.Plugin.AzureIllusion.State;

namespace Jellyfin.Plugin.AzureIllusion.Subtitles;

internal sealed record LiveFont(string MimeType, byte[] Bytes);

internal static class LiveSubtitlePlayback
{
    internal static async Task<(ManagedSubtitleDownload Record, byte[] Bytes)?> FindVerifiedAsync(
        IReadOnlyList<ManagedSubtitleDownload> records, string path, CancellationToken token)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var matches = records.Where(r => !r.Pending && AssFontCopy.IsSha256(r.Checksum) && r.Format?.ToLowerInvariant() is "ass" or "srt"
            && !string.IsNullOrEmpty(r.LocalPath) && path.Equals(r.LocalPath, comparison)).Take(2).ToArray();
        if (matches.Length != 1 || !Path.IsPathFullyQualified(path) || !File.Exists(path)) return null;
        await using var stream = File.OpenRead(path);
        var bytes = await AssFontCopy.ReadBoundedAsync(stream, SubtitleTimeAdjustment.MaximumBytes, token).ConfigureAwait(false);
        return Convert.ToHexStringLower(SHA256.HashData(bytes)).Equals(matches[0].Checksum, StringComparison.OrdinalIgnoreCase)
            ? (matches[0], bytes) : null;
    }

    // Nothing is sent to AzureIllusion until both the setting and explicit byte-level licence approvals are present.
    internal static async Task<LiveFont[]> FontsAsync(AzureIllusionApiClient client, ManagedSubtitleDownload record,
        string? configuredApproval, CancellationToken token, FontFileCache? cache = null,
        IReadOnlyList<EmbeddedFontFaces>? embedded = null)
    {
        var approved = (configuredApproval ?? "").Split([',', ';', ' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(AssFontCopy.IsSha256).Take(64).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (approved.Count == 0 || !string.Equals(record.Format, "ass", StringComparison.OrdinalIgnoreCase)) return [];
        var report = await client.GetSubtitleFontsAsync(record.ReleaseId, token).ConfigureAwait(false);
        if (!report.Applicable || !report.Complete || !report.ChecksumVerified
            || !string.Equals(record.Checksum, report.ChecksumSha256, StringComparison.OrdinalIgnoreCase)) return [];
        var wanted = report.Requirements.Where(r => r is { Status: "MATCHED", AutomaticDownload: true, SuggestedFont.RequiresConfirmation: false }
                && !(embedded?.Any(face => face.Covers(r.Family, r.Weight, r.Italic)) ?? false))
            .Select(r => r.SuggestedFont!.Sha256).Where(hash => hash is not null && approved.Contains(hash)).Select(hash => hash!)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) return [];
        var validated = await AssFontCopy.SelectWithCacheAsync(client, record.ReleaseId, wanted, cache, token).ConfigureAwait(false);
        var fonts = new List<LiveFont>();
        var total = 0;
        foreach (var font in validated)
        {
            if (!AssFontAttachment.VerifyFontPolicy(font.Data, out var extension) || total + font.Data.Length > 2 * 1024 * 1024) continue;
            total += font.Data.Length;
            fonts.Add(new(extension == "otf" ? "font/otf" : "font/ttf", font.Data));
        }
        return fonts.ToArray();
    }
}
