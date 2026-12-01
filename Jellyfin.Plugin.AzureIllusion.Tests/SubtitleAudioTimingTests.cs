using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Jellyfin.Plugin.AzureIllusion.Subtitles;

namespace Jellyfin.Plugin.AzureIllusion.Tests;

public sealed class SubtitleAudioTimingTests
{
    private static readonly int[] CueStarts = [4420, 6820, 10140, 12500, 17540, 20940, 27500, 29900, 32320, 38320, 41820, 44600, 47140, 52000];
    private static SubtitleSpeechInterval[] Cues(long start) => CueStarts.Select((s, i) => new SubtitleSpeechInterval(start+s, start+s+1200+(i%4)*220)).ToArray();

    [Theory]
    [InlineData(600)]
    [InlineData(-980)]
    public void Detector_RecommendsConsistentOffsetFromThreeIndependentSamples(int shift)
    {
        var windows = SubtitleAudioTiming.Windows(1_200_000);
        var readings = windows.Select(w => SubtitleAudioTiming.Estimate(w, SyntheticAudio(Cues(0), shift), Cues(w.BeginMs))).ToArray();
        var report = SubtitleAudioTiming.Combine(readings);
        Assert.Equal("AUDIO_CONSTANT_SHIFT", report.Status);
        Assert.Equal(shift, report.SuggestedOffsetMs);
    }

    [Fact]
    public void Detector_WithContinuousAudioOrDifferentEditsDoesNotChooseOffset()
    {
        var windows = SubtitleAudioTiming.Windows(600_000);
        var silent = SubtitleAudioTiming.Estimate(windows[0], new byte[960_000], Cues(windows[0].BeginMs));
        var dense = SubtitleAudioTiming.Estimate(windows[0], SyntheticAudio([new(0, 60_000)], 0), Cues(windows[0].BeginMs));
        Assert.Null(silent.OffsetMs);
        Assert.Null(dense.OffsetMs);
        var readings = windows.Select((w, index) => SubtitleAudioTiming.Estimate(w, SyntheticAudio(Cues(0), index * 480), Cues(w.BeginMs))).ToArray();
        Assert.Equal("AUDIO_INCONSISTENT", SubtitleAudioTiming.Combine(readings).Status);
        Assert.Null(SubtitleAudioTiming.Combine(readings).SuggestedOffsetMs);
        Assert.Empty(SubtitleAudioTiming.Windows(80_000));
    }

    [Fact]
    public void EmbeddedReference_CanCompareTimingPatternsWithoutMatchingWords()
    {
        const long duration = 900_000;
        var windows = SubtitleAudioTiming.Windows(duration);
        var original = windows.SelectMany(w => Cues(w.BeginMs)).ToArray();
        var reference = original.Select(c => new SubtitleSpeechInterval(c.StartMs + 940, c.EndMs + 940)).ToArray();
        var found = SubtitleAudioTiming.CompareTimelines(duration, original, reference);
        Assert.Equal("TEXT_TIMELINE_CONSTANT_SHIFT", found.Status);
        Assert.Equal(940, found.SuggestedOffsetMs);
        var changed = reference.Select(c => c.StartMs > windows[2].BeginMs
            ? new SubtitleSpeechInterval(c.StartMs + 900, c.EndMs + 900) : c).ToArray();
        Assert.Null(SubtitleAudioTiming.CompareTimelines(duration, original, changed).SuggestedOffsetMs);
    }

    [Theory]
    [InlineData("https://example.invalid/x.mkv", false)]
    [InlineData("some/foo.mkv", false)]
    [InlineData("//network/foo.mkv", false)]
    [InlineData("/srv/library/foo.strm", false)]
    [InlineData("/srv/library/foo.mkv", true)]
    [InlineData(@"D:\Media\foo.mp4", true)]
    public void LocalVideoFilter_DoesNotAllowUserSuppliedRemoteSources(string path, bool permitted)
        => Assert.Equal(permitted, SubtitleAudioTiming.IsLocalVideo(path));

    [Fact]
    public async Task FfmpegSmoke_WhenConfigured_ReadsOnlyTheSelectedTrack()
    {
        var encoder = Environment.GetEnvironmentVariable("AZURE_ASS_SMOKE_FFMPEG");
        if (string.IsNullOrEmpty(encoder)) return;
        var dir = Directory.CreateTempSubdirectory("azure-audio-smoke-");
        try
        {
            var video = Path.Combine(dir.FullName, "audio-fixture.mkv");
            var reference = Path.Combine(dir.FullName, "reference.srt");
            await File.WriteAllBytesAsync(reference, Reference(850));
            var cues = Cues(0);
            var gates = string.Join('+', cues.Select(c => FormattableString.Invariant($"between(t,{(c.StartMs+600)/1000d:0.000},{(c.EndMs+600)/1000d:0.000})")));
            var expression = "aevalsrc=0.35*sin(2*PI*440*t)*(" + gates.Replace(",", "\\,", StringComparison.Ordinal) + "):s=8000:d=60";
            var options = new ProcessStartInfo(encoder)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            };
            foreach (var arg in new[] { "-nostdin", "-loglevel", "error", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono:d=60",
                "-f", "lavfi", "-i", expression, "-i", reference, "-map", "0:a", "-map", "1:a", "-map", "2:s", "-c:a", "pcm_s16le", "-c:s", "srt", video })
                options.ArgumentList.Add(arg);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using (var process = Process.Start(options)!)
            {
                try
                {
                    var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
                    await process.WaitForExitAsync(timeout.Token);
                    Assert.True(process.ExitCode == 0, await errorTask);
                }
                finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            }
            var window = new AudioTimingWindow("Test", 0);
            var silent = await SubtitleAudioTiming.ExtractAsync(encoder, video, 0, window, timeout.Token);
            var audible = await SubtitleAudioTiming.ExtractAsync(encoder, video, 1, window, timeout.Token);
            Assert.Null(SubtitleAudioTiming.Estimate(window, silent, cues).OffsetMs);
            Assert.Equal(600, SubtitleAudioTiming.Estimate(window, audible, cues).OffsetMs);
            var embedded = await SubtitleAudioTiming.ExtractTextReferenceAsync(encoder, video, 2, timeout.Token);
            var report = SubtitleTimeAdjustment.AnalyzeReference(Reference(0), "srt", embedded, "srt");
            Assert.Equal("CONSTANT_SHIFT", report.Status);
            Assert.Equal(850, report.SuggestedOffsetMs);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("subrip", true)]
    [InlineData("ass", true)]
    [InlineData("hdmv_pgs_subtitle", false)]
    [InlineData("dvd_subtitle", false)]
    public void EmbeddedReference_AcceptsTextAndRejectsPictureFormats(string codec, bool supported)
        => Assert.Equal(supported, SubtitleAudioTiming.IsTextReference(codec));

    private static byte[] Reference(int offset) =>
        Encoding.UTF8.GetBytes(string.Join("\n\n", Enumerable.Range(0, 15).Select(i =>
        {
            var start = TimeSpan.FromMilliseconds(2000 + i * 7000 + offset);
            var end = start.Add(TimeSpan.FromSeconds(2));
            return FormattableString.Invariant($"{i + 1}\n{start:hh\\:mm\\:ss\\,fff} --> {end:hh\\:mm\\:ss\\,fff}\nPrzykładowy jednoznaczny dialog sceny {i}.");
        })));

    private static byte[] SyntheticAudio(IReadOnlyList<SubtitleSpeechInterval> periods, int shift)
    {
        var data = new byte[960_000];
        foreach (var cue in periods)
        {
            var a = Math.Max(0, (int)cue.StartMs + shift) * 8;
            var b = Math.Min(60_000, (int)cue.EndMs + shift) * 8;
            for (var i = a; i < b; i++)
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2), i % 2 == 0 ? (short)1500 : (short)-1500);
        }
        return data;
    }
}
