using System.Buffers.Binary;
using System.Text;
using Jellyfin.Plugin.AzureIllusion.Subtitles;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.AzureIllusion.Tests;

public sealed class EmbeddedFontFacesTests
{
    [Fact]
    public void SameFamilyIsInsufficient_WhenWeightOrItalicDiffers()
    {
        var face = Assert.IsType<EmbeddedFontFaces>(EmbeddedFontFaces.Parse(Font("Sample Sans", 700, 1)));
        Assert.True(face.Covers("  SAMPLE   Sans  ", 700, true));
        Assert.False(face.Covers("Sample Sans", 400, true));
        Assert.False(face.Covers("Sample Sans", 700, false));
        Assert.False(face.Covers("Another Sans", 700, true));
    }

    [Fact]
    public void IncompleteOrMalformedMetadataDoesNotDeclareCoverage()
    {
        var font = Font("Sample Sans", 400, 0);
        Assert.Null(EmbeddedFontFaces.Parse(font.AsSpan()[..^1]));
        "fvar"u8.CopyTo(font.AsSpan(12));
        Assert.Null(EmbeddedFontFaces.Parse(font));
        Assert.True(EmbeddedFontFaces.IsFont(new MediaAttachment { FileName = "FONT.TTC" }));
        Assert.False(EmbeddedFontFaces.IsFont(new MediaAttachment { FileName = "cover.png", MimeType = "image/png" }));
    }

    private static byte[] Font(string family, ushort weight, ushort selection)
    {
        var text = Encoding.BigEndianUnicode.GetBytes(family);
        const int os2 = 44, name = 108;
        var result = new byte[name + 18 + text.Length];
        result[1] = 1;
        static void Set16(byte[] output, int offset, ushort value)
            => BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(offset), value);
        static void Set32(byte[] output, int offset, uint value)
            => BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(offset), value);
        Set16(result, 4, 2);
        "OS/2"u8.CopyTo(result.AsSpan(12));
        Set32(result, 20, os2);
        Set32(result, 24, 64);
        "name"u8.CopyTo(result.AsSpan(28));
        Set32(result, 36, name);
        Set32(result, 40, (uint)(18 + text.Length));
        Set16(result, os2 + 4, weight);
        Set16(result, os2 + 62, selection);
        Set16(result, name + 2, 1);
        Set16(result, name + 4, 18);
        Set16(result, name + 6, 3);
        Set16(result, name + 12, 1);
        Set16(result, name + 14, (ushort)text.Length);
        text.CopyTo(result.AsSpan(name + 18));
        return result;
    }
}
