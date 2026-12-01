using System.Buffers.Binary;
using System.Text;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.AzureIllusion.Subtitles;

internal sealed record EmbeddedFontFaces(IReadOnlySet<string> Names, int Weight, bool Italic)
{
    private static readonly UnicodeEncoding Utf16Be = new(true, false, true);

    internal static bool IsFont(MediaAttachment attachment) =>
        attachment.MimeType is "application/vnd.ms-opentype" or "application/x-truetype-font" or "application/x-font-ttf"
            or "application/font-sfnt" or "font/otf" or "font/ttf" or "font/woff" or "font/woff2" or "font/collection"
        || attachment.Codec?.ToLowerInvariant() is "ttf" or "otf" or "woff" or "woff2"
        || Path.GetExtension(attachment.FileName)?.ToLowerInvariant() is ".ttf" or ".otf" or ".ttc" or ".otc" or ".woff" or ".woff2";

    internal bool Covers(string family, int weight, bool italic)
        => weight == Weight && italic == Italic && Names.Contains(Normalize(family));

    internal static async Task<EmbeddedFontFaces[]?> InspectAsync(string encoder, string path, IReadOnlyList<MediaAttachment> attachments, CancellationToken token)
    {
        var fonts = attachments.Where(IsFont).ToArray();
        if (fonts.Length == 0) return [];
        if (fonts.Length > 8 || !Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase)) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromMilliseconds(1100));
        var result = new List<EmbeddedFontFaces>();
        try
        {
            foreach (var attachment in fonts)
            {
                var bytes = await SubtitleAudioTiming.ReadFontAttachmentAsync(encoder, path, attachment.Index, budget.Token).ConfigureAwait(false);
                var face = Parse(bytes);
                // If the exact renderer face is uncertain, preserve Jellyfin's original attachment priority.
                if (face is null) return null;
                result.Add(face);
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or InvalidDataException
            or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception)
        { return null; }
        return result.ToArray();
    }

    internal static EmbeddedFontFaces? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || (!data[..4].SequenceEqual(new byte[] { 0, 1, 0, 0 }) && !data[..4].SequenceEqual("OTTO"u8))) return null;
        var count = U16(data[4..]);
        if (count is 0 or > 128 || 12 + count * 16 > data.Length) return null;
        ReadOnlySpan<byte> os2 = default, name = default;
        for (var i = 0; i < count; i++)
        {
            var row = data.Slice(12 + i * 16, 16);
            var tag = row[..4];
            // Variable fonts and collections cannot be identified as one static weight/style.
            if (tag.SequenceEqual("fvar"u8)) return null;
            if (!tag.SequenceEqual("OS/2"u8) && !tag.SequenceEqual("name"u8)) continue;
            var start = BinaryPrimitives.ReadUInt32BigEndian(row[8..]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(row[12..]);
            if (start < 12 + count * 16 || start > data.Length || length > data.Length - start) return null;
            var table = data.Slice((int)start, (int)length);
            if (tag.SequenceEqual("OS/2"u8)) { if (!os2.IsEmpty) return null; os2 = table; }
            else { if (!name.IsEmpty) return null; name = table; }
        }
        if (os2.Length < 64 || name.Length < 6 || U16(name) > 1) return null;
        var weight = U16(os2[4..]);
        if (weight is < 1 or > 1000) return null;
        var italic = (U16(os2[62..]) & 0x201) != 0;
        var namesCount = U16(name[2..]);
        var stringStart = U16(name[4..]);
        if (namesCount is 0 or > 2048 || stringStart < 6 + namesCount * 12 || stringStart > name.Length) return null;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < namesCount; i++)
        {
            var row = name.Slice(6 + 12 * i, 12);
            if (U16(row) is not (0 or 3) || U16(row[6..]) is not (1 or 4 or 6 or 16 or 21)) continue;
            var length = U16(row[8..]);
            var start = stringStart + U16(row[10..]);
            if (length is 0 or > 512 || length % 2 != 0 || start > name.Length || length > name.Length - start) continue;
            try
            {
                var value = Normalize(Utf16Be.GetString(name.Slice(start, length)));
                if (value.Length > 0) names.Add(value);
            }
            catch (ArgumentException) { }
        }
        return names.Count == 0 ? null : new(names, weight, italic);
    }

    private static int U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16BigEndian(bytes);
    private static string Normalize(string value) => string.Join(' ', value.Normalize(NormalizationForm.FormKC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
