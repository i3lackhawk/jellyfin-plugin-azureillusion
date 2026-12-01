using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using Jellyfin.Plugin.AzureIllusion.Api;

namespace Jellyfin.Plugin.AzureIllusion.Subtitles;

/// <summary>Manual preview. Does not attach the result to Jellyfin or enter it in managed-download state.</summary>
internal static class AssFontCopy
{
    // Keep repeated UI requests from running multiple archive and encoding jobs at once.
    private static readonly SemaphoreSlim CopyGate = new(1, 1);
    internal static bool IsSha256(string? text)
        => text is { Length: 64 } && text.All(char.IsAsciiHexDigit);

    internal static async Task<AssFontAttachmentResult> PrepareAsync(AzureIllusionApiClient api, string releaseId,
        IReadOnlyList<string> approved, CancellationToken token, FontFileCache? cache = null, byte[]? localOriginal = null)
    {
        if (approved.Count is 0 or > 8 || approved.Any(hash => !IsSha256(hash)))
            throw new InvalidDataException("Wybierz od 1 do 8 czcionek z potwierdzoną zgodą na osadzanie.");
        if (!await CopyGate.WaitAsync(0, token).ConfigureAwait(false))
            throw new InvalidDataException("Trwa już przygotowywanie kopii. Spróbuj za chwilę.");
        try
        {
            var report = await api.GetSubtitleFontsAsync(releaseId, token).ConfigureAwait(false);
            if (!report.Applicable || !report.Complete || !report.ChecksumVerified || !IsSha256(report.ChecksumSha256) || report.Format != "ASS")
                throw new InvalidDataException("Wersja próbna wymaga pliku ASS i pełnej listy czcionek z potwierdzoną sumą napisów.");
            var eligible = report.Requirements.Where(r => r is { Status: "MATCHED", AutomaticDownload: true, SuggestedFont.RequiresConfirmation: false })
                .Select(r => r.SuggestedFont!.Sha256).Where(IsSha256).Select(hash => hash!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var wanted = approved.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!wanted.IsSubsetOf(eligible)) throw new InvalidDataException("Co najmniej jedna zgoda nie odpowiada obecnej liście dokładnych dopasowań.");
            var original = localOriginal;
            if (original is null)
            {
                await using var stream = await api.DownloadSubtitleAsync(releaseId, token).ConfigureAwait(false);
                original = await ReadBoundedAsync(stream, AssFontAttachment.MaximumSubtitleBytes, token).ConfigureAwait(false);
            }
            if (!Convert.ToHexStringLower(SHA256.HashData(original)).Equals(report.ChecksumSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Plik napisów zmienił się. Odśwież wykaz czcionek.");
            var originalCheck = AssFontAttachment.Prepare(original, []);
            if (originalCheck.Status != "font-count") return originalCheck;
            var selected = await SelectWithCacheAsync(api, releaseId, wanted, cache, token).ConfigureAwait(false);
            return AssFontAttachment.Prepare(original, selected);
        }
        finally { CopyGate.Release(); }
    }

    internal static async Task<ApprovedAssFont[]> SelectWithCacheAsync(AzureIllusionApiClient api, string releaseId,
        HashSet<string> wanted, FontFileCache? cache, CancellationToken token)
    {
        async Task<ApprovedAssFont[]> FetchAsync(HashSet<string> missing, CancellationToken ct)
        {
            var zip = await api.DownloadFontBundleForCopyAsync(releaseId, ct).ConfigureAwait(false);
            return await SelectArchiveFontsAsync(zip, missing, ct).ConfigureAwait(false);
        }
        return cache is null ? await FetchAsync(wanted, token).ConfigureAwait(false)
            : await cache.GetAsync(wanted, FetchAsync, token).ConfigureAwait(false);
    }

    internal static async Task<ApprovedAssFont[]> SelectArchiveFontsAsync(byte[] archive, HashSet<string> wanted, CancellationToken token)
    {
        using var input = new MemoryStream(archive, writable: false);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        if (zip.Entries.Count > 64 || zip.Entries.Sum(entry => entry.Length) > 24L * 1024 * 1024)
            throw new InvalidDataException("Paczka czcionek za duża do tego podglądu.");
        var matches = new Dictionary<string, ApprovedAssFont>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            if (entry.Length is 0 or > AssFontAttachment.MaximumSingleFontBytes) continue;
            if (!entry.Name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) && !entry.Name.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)) continue;
            // Never extract paths or trust a filename to identify a font.
            await using var stream = entry.Open();
            var bytes = await ReadBoundedAsync(stream, AssFontAttachment.MaximumSingleFontBytes, token).ConfigureAwait(false);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (wanted.Contains(hash)) matches.TryAdd(hash, new(bytes, hash));
        }
        if (matches.Count != wanted.Count) throw new InvalidDataException("Nie znaleziono zatwierdzonych plików czcionek o właściwej sumie.");
        return matches.Values.OrderBy(font => font.Sha256, StringComparer.Ordinal).ToArray();
    }

    internal static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit, CancellationToken token)
    {
        using var output = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            while (true)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                if (n == 0) return output.ToArray();
                if (output.Length + n > limit) throw new InvalidDataException("Pobrany plik przekracza limit rozmiaru.");
                output.Write(buffer, 0, n);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
