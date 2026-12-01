using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Diagnostics;
using Jellyfin.Plugin.AzureIllusion.Subtitles;

namespace Jellyfin.Plugin.AzureIllusion.Tests;

public sealed class AssFontCopyTests
{
    private const string Events = "[Events]\r\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\r\nDialogue: 0,0:00:01.00,0:00:02.30,Default,,0,0,0,,Zażółć gęślą jaźń";
    private static byte[] Ass(string beforeEvents = "") => Encoding.UTF8.GetBytes("\uFEFF[Script Info]\r\nScriptType: v4.00+\r\n\r\n" + beforeEvents + Events);
    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    [Theory]
    [InlineData(120)]
    [InlineData(121)]
    [InlineData(122)]
    public void EmbeddedData_RoundTripsAndLeavesTimingsAndPolishTextUnchanged(int length)
    {
        var original = Ass();
        var font = Font(0, length);
        var result = AssFontAttachment.Prepare(original, [new(font, Sha(font)), new(font, Sha(font))]);
        Assert.Equal("embedded", result.Status);
        Assert.Equal(1, result.FontCount);
        var text = Encoding.UTF8.GetString(result.Content);
        Assert.StartsWith("\uFEFF", text);
        Assert.EndsWith(Events, text);
        var start = text.IndexOf("[Fonts]\r\n", StringComparison.Ordinal);
        var end = text.IndexOf("[Events]", StringComparison.Ordinal);
        Assert.Equal(original, Encoding.UTF8.GetBytes(text.Remove(start, end - start)));
        var data = text[start..end].Split("\r\n", StringSplitOptions.RemoveEmptyEntries)[2..];
        Assert.All(data[..^1], line => Assert.Equal(80, line.Length));
        var binary = new List<byte>();
        var bits = 0;
        var accumulator = 0;
        foreach (var value in string.Concat(data).Select(character => character - 33))
        {
            accumulator = (accumulator << 6) | value;
            bits += 6;
            if (bits >= 8) { bits -= 8; binary.Add((byte)(accumulator >> bits)); }
        }
        Assert.Equal(font, binary);
        Assert.Same(result.Content, AssFontAttachment.Prepare(result.Content, [new(font, Sha(font))]).Content);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(512)]
    public void RestrictiveFontFlags_KeepOriginal(ushort flags)
    {
        var original = Ass();
        var font = Font(flags);
        var result = AssFontAttachment.Prepare(original, [new(font, Sha(font))]);
        Assert.Equal("font-not-embeddable", result.Status);
        Assert.Same(original, result.Content);
    }

    [Fact]
    public void WrongHashAndNonUtf8DoNotProduceCopies()
    {
        var original = Ass();
        Assert.Same(original, AssFontAttachment.Prepare(original, [new(Font(0), new string('0', 64))]).Content);
        var legacy = new byte[] { 0xff, 0x80 };
        Assert.Equal("unsupported-encoding", AssFontAttachment.Prepare(legacy, []).Status);
    }

    [Fact]
    public async Task BundleChoosesExactApprovedBytesRegardlessOfSimilarNames()
    {
        var font = Font(0);
        var notApproved = Font(0, 130);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using (var stream = zip.CreateEntry("SameName.ttf").Open()) await stream.WriteAsync(notApproved);
            await using (var stream = zip.CreateEntry("another-folder/SameName.ttf").Open()) await stream.WriteAsync(font);
        }
        var selected = await AssFontCopy.SelectArchiveFontsAsync(buffer.ToArray(), [Sha(font)], CancellationToken.None);
        Assert.Equal(font, Assert.Single(selected).Data);
        await Assert.ThrowsAsync<InvalidDataException>(() => AssFontCopy.SelectArchiveFontsAsync(buffer.ToArray(), [new string('0', 64)], CancellationToken.None));
    }

    [Fact]
    public async Task LibassSmoke_WhenConfigured_RendersPolishTextWithEmbeddedGeist()
    {
        var fixture = Environment.GetEnvironmentVariable("AZURE_ASS_SMOKE_FONT");
        if (string.IsNullOrEmpty(fixture)) return; // Local smoke only; CI does not depend on FFmpeg or system fonts.
        var font = await File.ReadAllBytesAsync(fixture);
        const string style = "[V4+ Styles]\r\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\r\nStyle: Default,Geist,24,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,1,0,2,10,10,10,1\r\n\r\n";
        var prepared = AssFontAttachment.Prepare(Ass(style), [new(font, Sha(font))]);
        Assert.Equal(1, prepared.FontCount);
        var dir = Directory.CreateTempSubdirectory("azure-ass-smoke-");
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(dir.FullName, "embedded.ass"), prepared.Content);
            var options = new ProcessStartInfo(Environment.GetEnvironmentVariable("AZURE_ASS_SMOKE_FFMPEG") ?? "ffmpeg")
            {
                WorkingDirectory = dir.FullName, UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true,
            };
            foreach (var arg in new[] { "-nostdin", "-hide_banner", "-loglevel", "verbose", "-f", "lavfi", "-i", "color=s=384x216:d=2:r=2", "-vf", "ass=embedded.ass", "-f", "null", "-" })
                options.ArgumentList.Add(arg);
            using var process = Process.Start(options)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var logTask = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(); } throw; }
            var log = await logTask;
            Assert.True(process.ExitCode == 0, log);
            Assert.Matches(@"(?im)^.*fontselect:.*\bGeist\b.*->.*\bGeist(?:-Regular)?\b", log);
            Assert.DoesNotContain("Glyph 0x", log, StringComparison.OrdinalIgnoreCase);
        }
        finally { dir.Delete(recursive: true); }
    }

    internal static byte[] Font(ushort flags, int length = 120)
    {
        var data = new byte[length];
        data[1] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), 1);
        "OS/2"u8.CopyTo(data.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20), 28);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(24), (uint)(data.Length - 28));
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(36), flags);
        return data;
    }
}
