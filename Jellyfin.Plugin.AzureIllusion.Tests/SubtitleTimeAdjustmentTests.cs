using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.AzureIllusion.Subtitles;
using Jellyfin.Plugin.AzureIllusion.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.AzureIllusion.Tests;

public sealed class SubtitleTimeAdjustmentTests
{
    [Fact]
    public void ShiftSrt_ChangesOnlyTimeCodes()
    {
        const string input = "\uFEFF1\r\n00:00:02,012 --> 00:00:03,012 X1:002\r\nZażółć: 00:00:02,012 --> 00:00:03,012\r\n\r\n";
        const string output = "\uFEFF1\r\n00:00:02,862 --> 00:00:03,862 X1:002\r\nZażółć: 00:00:02,012 --> 00:00:03,012\r\n\r\n";
        var original = Encoding.UTF8.GetBytes(input);
        var snapshot = SHA256.HashData(original);
        var result = SubtitleTimeAdjustment.Shift(original, "srt", 850);
        Assert.Equal(output, Encoding.UTF8.GetString(result.Content));
        Assert.Equal(snapshot, SHA256.HashData(original));
        Assert.Equal(2862, Assert.Single(result.Samples).AdjustedMs);
    }

    [Fact]
    public void ShiftAss_RoundsToCentisecondsAndPreservesFontsAndKaraoke()
    {
        const string head = "[Script Info]\nScriptType: v4.00+\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n";
        const string dialogue = "Dialogue: 0,0:00:02.03,0:00:03.27,Default,,0,0,0,,{\\k15\\move(1,2,3,4,0,140)}ą, ę\n";
        var font = AssFontCopyTests.Font(0);
        var embedded = AssFontAttachment.Prepare(Encoding.UTF8.GetBytes(head + dialogue),
            [new(font, Convert.ToHexStringLower(SHA256.HashData(font)))]);
        Assert.Equal(1, embedded.FontCount);
        var result = SubtitleTimeAdjustment.Shift(embedded.Content, "ass", 855);
        Assert.Equal(860, result.AppliedOffsetMs);
        var expected = Encoding.UTF8.GetString(embedded.Content).Replace("0:00:02.03,0:00:03.27", "0:00:02.89,0:00:04.13", StringComparison.Ordinal);
        Assert.Equal(expected, Encoding.UTF8.GetString(result.Content));
    }

    [Fact]
    public void UnsafeOffsetsAndMalformedTimingsFailWithoutClipping()
    {
        var valid = Encoding.UTF8.GetBytes("1\n00:00:00,100 --> 00:00:01,100\nTest\n");
        Assert.Throws<InvalidDataException>(() => SubtitleTimeAdjustment.Shift(valid, "srt", -101));
        Assert.Throws<InvalidDataException>(() => SubtitleTimeAdjustment.Shift(valid, "srt", 120001));
        Assert.Throws<InvalidDataException>(() => SubtitleTimeAdjustment.Shift(Encoding.UTF8.GetBytes("1\n00:00:63,000 --> 00:00:64,000\nInvalid\n"), "srt", 10));
        Assert.Same(valid, SubtitleTimeAdjustment.Shift(valid, "srt", 0).Content);
    }

    [Theory]
    [InlineData(0, "CONSTANT_SHIFT", 850)]
    [InlineData(1, "ALREADY_ALIGNED", null)]
    [InlineData(2, "POSSIBLE_DRIFT", null)]
    [InlineData(3, "DIFFERENT_EDIT", null)]
    [InlineData(4, "INSUFFICIENT", null)]
    public void ReferenceAnalysis_OnlyRecommendsWellSupportedConstantOffsets(int kind, string status, int? offset)
    {
        var input = Fixture(_ => 0);
        var reference = kind switch
        {
            0 => Fixture(_ => 850),
            1 => Fixture(_ => 20),
            2 => Fixture(i => i * 210),
            3 => Fixture(i => i >= 6 ? 2300 : 0),
            _ => Fixture(_ => 850, "Tekst zupełnie innego odcinka."),
        };
        var found = SubtitleTimeAdjustment.AnalyzeReference(input, "srt", reference, "srt");
        Assert.Equal(status, found.Status);
        Assert.Equal((long?)offset, found.SuggestedOffsetMs);
        if (kind < 4)
        {
            Assert.Equal(15, found.Anchors);
            Assert.Equal(3, found.Samples.Count);
        }
    }

    [Fact]
    public async Task AdminTimingEndpoint_PreviewHasNoFileAndCopyKeepsFormat()
    {
        var source = Fixture(_ => 0);
        using var buffer = new MemoryStream(source);
        var form = new FormFile(buffer, 0, source.Length, "subtitle", "local-test.srt");
        var controller = new PluginApiController(null!, null!, null!);
        var preview = await controller.SubtitleTiming(form, null, "preview", 850, CancellationToken.None);
        Assert.IsType<OkObjectResult>(preview);
        var copy = Assert.IsType<FileContentResult>(await controller.SubtitleTiming(form, null, "copy", 850, CancellationToken.None));
        Assert.Equal("napisy-z-korekta.srt", copy.FileDownloadName);
        Assert.Equal(Fixture(_ => 850), copy.FileContents);
        Assert.IsType<ConflictObjectResult>(await controller.SubtitleTiming(form, null, "copy", 0, CancellationToken.None));
        Assert.IsType<BadRequestObjectResult>(await controller.SubtitleTiming(form, null, "analyze", null, CancellationToken.None));
    }

    private static byte[] Fixture(Func<int, int> offset, string prefix = "Dłuższa unikalna kwestia sceny testowej") =>
        Encoding.UTF8.GetBytes(string.Join("\n\n", Enumerable.Range(0, 15).Select(i =>
        {
            var start = TimeSpan.FromMilliseconds(2000 + i * 11000 + offset(i));
            var end = start.Add(TimeSpan.FromSeconds(2));
            return FormattableString.Invariant($"{i + 1}\n{start:hh\\:mm\\:ss\\,fff} --> {end:hh\\:mm\\:ss\\,fff}\n{prefix} {i}.");
        })));
}
