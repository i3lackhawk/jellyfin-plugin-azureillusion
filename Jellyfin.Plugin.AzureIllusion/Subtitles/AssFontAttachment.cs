using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.AzureIllusion.Subtitles;

internal sealed record ApprovedAssFont(byte[] Data, string Sha256);
internal sealed record AssFontAttachmentResult(byte[] Content, int FontCount, string Status);

/// <summary>Produces a local UTF-8 ASS/SSA copy; never changes the original bytes.</summary>
internal static partial class AssFontAttachment
{
    internal const int MaximumSubtitleBytes = 5 * 1024 * 1024;
    internal const int MaximumSingleFontBytes = 2 * 1024 * 1024;
    private const int MaximumCombinedFontBytes = 4 * 1024 * 1024;
    private const int MaximumFonts = 8;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    [GeneratedRegex(@"(?:\A|(?<=[\r\n]))[\t ]*\[Fonts\][\t ]*(?=\r|\n|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FontsSection();
    [GeneratedRegex(@"(?:\A|(?<=[\r\n]))[\t ]*\[Events\][\t ]*(?=\r|\n|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EventsSection();

    internal static AssFontAttachmentResult Prepare(byte[] original, IEnumerable<ApprovedAssFont> approved)
    {
        AssFontAttachmentResult Unchanged(string status) => new(original, 0, status);
        if (original.Length is 0 or > MaximumSubtitleBytes) return Unchanged("subtitle-size");
        string text;
        try { text = StrictUtf8.GetString(original); }
        catch (DecoderFallbackException) { return Unchanged("unsupported-encoding"); }
        if (text.Contains('\0') || !text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith("[Script Info]", StringComparison.OrdinalIgnoreCase))
            return Unchanged("not-ass");
        if (FontsSection().IsMatch(text)) return Unchanged("already-embedded");
        var events = EventsSection().Matches(text);
        if (events.Count != 1) return Unchanged("invalid-events-section");

        var candidates = approved.Take(MaximumFonts + 1).ToArray();
        if (candidates.Length is 0 or > MaximumFonts) return Unchanged("font-count");
        var files = new List<(byte[] Bytes, string Filename)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var total = 0;
        foreach (var font in candidates)
        {
            if (font.Data.Length is 0 or > MaximumSingleFontBytes
                || !VerifyFontPolicy(font.Data, out var extension))
                return Unchanged("font-not-embeddable");
            var actual = Convert.ToHexStringLower(SHA256.HashData(font.Data));
            if (!actual.Equals(font.Sha256, StringComparison.OrdinalIgnoreCase)) return Unchanged("font-checksum");
            if (!seen.Add(actual)) continue;
            total += font.Data.Length;
            if (total > MaximumCombinedFontBytes) return Unchanged("font-size");
            files.Add((font.Data, "azure-" + actual[..24] + "." + extension));
        }

        var firstNewline = text.IndexOfAny(['\n', '\r']);
        var newline = firstNewline >= 0 && text[firstNewline] == '\r'
            ? firstNewline + 1 < text.Length && text[firstNewline + 1] == '\n' ? "\r\n" : "\r" : "\n";
        var block = new StringBuilder(total * 4 / 3 + files.Count * 64);
        block.Append("[Fonts]").Append(newline);
        foreach (var file in files)
        {
            block.Append("fontname: ").Append(file.Filename).Append(newline);
            AppendEncoded(block, file.Bytes, newline);
            block.Append(newline);
        }
        return new(StrictUtf8.GetBytes(text.Insert(events[0].Index, block.ToString())), files.Count, "embedded");
    }

    internal static bool VerifyFontPolicy(ReadOnlySpan<byte> data, out string extension)
    {
        extension = "";
        if (data.Length < 12) return false;
        if (data[..4].SequenceEqual(new byte[] { 0, 1, 0, 0 })) extension = "ttf";
        else if (data[..4].SequenceEqual("OTTO"u8)) extension = "otf";
        else return false; // Collections, variable-font instances and wrapper formats are outside this pilot.
        var count = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        if (count is 0 or > 128 || 12 + count * 16 > data.Length) return false;
        ushort? flags = null;
        var tables = new HashSet<uint>();
        for (var i = 0; i < count; i++)
        {
            var record = data.Slice(12 + i * 16, 16);
            var tag = BinaryPrimitives.ReadUInt32BigEndian(record);
            var start = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            if (!tables.Add(tag) || start < 12 + count * 16 || start > data.Length || length > data.Length - start) return false;
            if (record[..4].SequenceEqual("fvar"u8)) return false;
            if (!record[..4].SequenceEqual("OS/2"u8)) continue;
            if (length < 10) return false;
            flags = BinaryPrimitives.ReadUInt16BigEndian(data.Slice((int)start + 8, 2));
        }
        // Technical permission is only an extra guard: the caller must explicitly approve the hash.
        // Accept installable embedding; 0x0100 is compatible here because we do not subset.
        return flags is 0 or 0x0100;
    }

    private static void AppendEncoded(StringBuilder output, ReadOnlySpan<byte> data, string newline)
    {
        var col = 0;
        void Write(int value)
        {
            output.Append((char)(value + 33));
            if (++col == 80) { output.Append(newline); col = 0; }
        }
        for (var i = 0; i < data.Length; i += 3)
        {
            var a = data[i];
            var b = i + 1 < data.Length ? data[i + 1] : 0;
            var c = i + 2 < data.Length ? data[i + 2] : 0;
            Write(a >> 2);
            Write(((a & 3) << 4) | (b >> 4));
            if (i + 1 < data.Length) Write(((b & 15) << 2) | (c >> 6));
            if (i + 2 < data.Length) Write(c & 63);
        }
        if (col != 0) output.Append(newline);
    }
}
