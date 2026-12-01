using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.AzureIllusion.Subtitles;

internal sealed record AudioTimingWindow(string Position, long BeginMs);
internal sealed record AudioTimingEstimate(string Position, long BeginMs, int? OffsetMs, double? Correlation);
internal sealed record AudioTimingReport(string Status, int? SuggestedOffsetMs, IReadOnlyList<AudioTimingEstimate> Windows);

/// <summary>Local, opt-in audio activity comparison. Results are suggestions, never verified timing.</summary>
internal static partial class SubtitleAudioTiming
{
    internal const int WindowMs = 60_000;
    internal const int SampleRate = 8000;
    internal const int MaximumShiftMs = 4000;
    private const int FrameMs = 20;
    private const int FrameCount = WindowMs / FrameMs;
    private const int MaximumPcmBytes = SampleRate * 2 * WindowMs / 1000;

    [GeneratedRegex(@"^(?:[a-zA-Z]:[\\/]|/)", RegexOptions.CultureInvariant)]
    private static partial Regex LocalAbsolutePath();

    internal static bool IsLocalVideo(string? path)
        => path is not null && LocalAbsolutePath().IsMatch(path) && !path.StartsWith("//", StringComparison.Ordinal)
            && !path.Contains("://", StringComparison.Ordinal) && path.IndexOfAny(['\0', '\n', '\r']) < 0
            && Path.GetExtension(path).ToLowerInvariant() is ".mkv" or ".mp4" or ".m4v" or ".avi" or ".mov" or ".ts" or ".m2ts";

    internal static bool IsTextReference(string? codec)
        => codec?.ToLowerInvariant() is "subrip" or "srt" or "ass" or "ssa" or "webvtt" or "mov_text" or "text";

    internal static AudioTimingWindow[] Windows(long mediaDurationMs)
    {
        if (mediaDurationMs < WindowMs * 3 || mediaDurationMs > 6 * 3_600_000L) return [];
        return [new("Początek", 1000), new("Środek", (mediaDurationMs - WindowMs) / 2), new("Koniec", mediaDurationMs - WindowMs - 1000)];
    }

    internal static async Task<AudioTimingReport> AnalyzeAsync(string encoder, string videoPath, int streamIndex, long durationMs,
        IReadOnlyList<SubtitleSpeechInterval> subtitles, CancellationToken token)
    {
        if (!IsLocalVideo(videoPath) || streamIndex < 0 || !Path.IsPathFullyQualified(encoder) || !File.Exists(encoder))
            throw new InvalidDataException("Wymagany jest lokalny plik wideo oraz FFmpeg skonfigurowany w Jellyfin.");
        var windows = Windows(durationMs);
        if (windows.Length != 3 || subtitles.Count < 18) return new("AUDIO_INSUFFICIENT", null, []);
        var results = new List<AudioTimingEstimate>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        foreach (var window in windows)
        {
            var pcm = await ExtractAsync(encoder, videoPath, streamIndex, window, timeout.Token).ConfigureAwait(false);
            results.Add(Estimate(window, pcm, subtitles));
        }
        return Combine(results);
    }

    internal static AudioTimingReport Combine(IReadOnlyList<AudioTimingEstimate> results)
    {
        if (results.Count != 3 || results.Any(result => result.OffsetMs is null))
            return new("AUDIO_INSUFFICIENT", null, results);
        var shifts = results.Select(result => result.OffsetMs!.Value).Order().ToArray();
        if (shifts[^1] - shifts[0] > 200) return new("AUDIO_INCONSISTENT", null, results);
        if (Math.Abs(shifts[1]) <= 80) return new("AUDIO_ALREADY_ALIGNED", null, results);
        return new("AUDIO_CONSTANT_SHIFT", shifts[1], results);
    }

    internal static AudioTimingEstimate Estimate(AudioTimingWindow window, byte[] pcm, IReadOnlyList<SubtitleSpeechInterval> subtitles)
    {
        AudioTimingEstimate NoMatch() => new(window.Position, window.BeginMs, null, null);
        var stride = SampleRate * FrameMs / 1000 * 2;
        var frames = Math.Min(FrameCount, pcm.Length / stride);
        if (frames < FrameCount - 20) return NoMatch();
        var amplitudes = new double[frames];
        for (var i = 0; i < frames; i++)
        {
            long squared = 0;
            for (var j = 0; j < stride; j += 2)
            {
                var sample = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * stride + j, 2));
                squared += (long)sample * sample;
            }
            amplitudes[i] = Math.Sqrt(squared / (stride / 2.0));
        }
        var sorted = amplitudes.Order().ToArray();
        var floor = sorted[sorted.Length / 5];
        var ceiling = sorted[sorted.Length * 4 / 5];
        if (ceiling < Math.Max(120, floor * 2.1) || ceiling - floor < 100) return NoMatch();
        var threshold = Math.Max(75, floor + (ceiling - floor) * 0.22);
        var activity = amplitudes.Select(value => value >= threshold).ToArray();
        return EstimateActivity(window, activity, subtitles, 0.56, 0.09);
    }

    internal static AudioTimingReport CompareTimelines(long durationMs, IReadOnlyList<SubtitleSpeechInterval> source,
        IReadOnlyList<SubtitleSpeechInterval> reference)
    {
        var windows = Windows(durationMs);
        if (windows.Length != 3 || source.Count < 18 || reference.Count < 18) return new("TEXT_TIMELINE_INSUFFICIENT", null, []);
        var results = windows.Select(window =>
        {
            var activity = new bool[FrameCount];
            foreach (var cue in reference.Where(cue => cue.EndMs > window.BeginMs && cue.StartMs < window.BeginMs + WindowMs))
            {
                var a = (int)Math.Clamp((cue.StartMs - window.BeginMs) / FrameMs, 0, FrameCount);
                var b = (int)Math.Clamp((cue.EndMs - window.BeginMs) / FrameMs, 0, FrameCount);
                for (var i = a; i < b; i++) activity[i] = true;
            }
            return EstimateActivity(window, activity, source, 0.74, 0.14);
        }).ToArray();
        var report = Combine(results);
        return report with { Status = "TEXT_TIMELINE_" + report.Status["AUDIO_".Length..] };
    }

    private static AudioTimingEstimate EstimateActivity(AudioTimingWindow window, bool[] activity,
        IReadOnlyList<SubtitleSpeechInterval> subtitles, double minScore, double minSeparation)
    {
        AudioTimingEstimate NoMatch() => new(window.Position, window.BeginMs, null, null);
        var frames = activity.Length;
        var labels = new bool[frames];
        var selected = subtitles.Where(value => value.StartMs >= window.BeginMs + MaximumShiftMs
            && value.EndMs <= window.BeginMs + (frames * FrameMs) - MaximumShiftMs).ToArray();
        if (selected.Length < 6) return NoMatch();
        foreach (var value in selected)
        {
            var a = (int)((value.StartMs - window.BeginMs) / FrameMs);
            var b = (int)((value.EndMs - window.BeginMs) / FrameMs);
            for (var i = a; i < b; i++) labels[i] = true;
        }

        var margin = MaximumShiftMs / FrameMs;
        var n = frames - 2 * margin;
        var cueFrames = labels.Skip(margin).Take(n).Count(value => value);
        if (cueFrames < n * 0.12 || cueFrames > n * 0.78) return NoMatch();
        var scores = new List<(int Shift, double Score)>();
        for (var shift = -margin; shift <= margin; shift++)
        {
            int audioFrames = 0, overlap = 0;
            for (var i = margin; i < frames - margin; i++)
            {
                if (!activity[i + shift]) continue;
                audioFrames++;
                if (labels[i]) overlap++;
            }
            var denom = Math.Sqrt((double)cueFrames * (n - cueFrames) * audioFrames * (n - audioFrames));
            if (denom > 0) scores.Add((shift, (n * overlap - cueFrames * audioFrames) / denom));
        }
        if (scores.Count == 0) return NoMatch();
        var best = scores.OrderByDescending(x => x.Score).First();
        var alternatives = scores.Where(x => Math.Abs(best.Shift - x.Shift) >= 300 / FrameMs).Select(x => x.Score).ToArray();
        if (alternatives.Length == 0) return NoMatch();
        var outsidePeak = alternatives.Max();
        if (Math.Abs(best.Shift) == margin || best.Score < minScore || best.Score - outsidePeak < minSeparation) return NoMatch();
        return new(window.Position, window.BeginMs, best.Shift * FrameMs, Math.Round(best.Score, 2));
    }

    internal static async Task<byte[]> ExtractAsync(string encoder, string path, int streamIndex, AudioTimingWindow window, CancellationToken token)
    {
        return await ReadEncoderAsync(encoder, path,
            ["-threads", "1", "-ss", (window.BeginMs / 1000d).ToString("0.000", CultureInfo.InvariantCulture)],
            ["-map", FormattableString.Invariant($"0:{streamIndex}"), "-vn", "-sn", "-dn", "-t",
             (WindowMs / 1000).ToString(CultureInfo.InvariantCulture), "-ac", "1", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture),
             "-af", "highpass=f=180,lowpass=f=3500", "-f", "s16le", "pipe:1"],
            MaximumPcmBytes + 4096, token).ConfigureAwait(false);
    }

    internal static async Task<byte[]> ExtractTextReferenceAsync(string encoder, string path, int streamIndex, CancellationToken token)
    {
        if (streamIndex < 0) throw new InvalidDataException("Wybierz prawidłowy indeks ścieżki tekstowej.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        return await ReadEncoderAsync(encoder, path, ["-threads", "1"],
            ["-map", FormattableString.Invariant($"0:{streamIndex}"), "-vn", "-an", "-dn", "-c:s", "srt", "-f", "srt", "pipe:1"],
            SubtitleTimeAdjustment.MaximumBytes, timeout.Token).ConfigureAwait(false);
    }

    internal static Task<byte[]> ReadFontAttachmentAsync(string encoder, string path, int streamIndex, CancellationToken token)
    {
        if (streamIndex < 0) throw new InvalidDataException("Nieprawidłowy indeks załącznika.");
        return ReadEncoderAsync(encoder, path, [FormattableString.Invariant($"-dump_attachment:{streamIndex}"), "pipe:1"],
            ["-t", "0", "-f", "null", "-"], AssFontAttachment.MaximumSingleFontBytes, token);
    }

    private static async Task<byte[]> ReadEncoderAsync(string encoder, string path, IReadOnlyList<string> beforeInput,
        IReadOnlyList<string> afterInput, int limit, CancellationToken token)
    {
        if (!IsLocalVideo(path) || !Path.IsPathFullyQualified(encoder) || !File.Exists(encoder))
            throw new InvalidDataException("Wymagany jest lokalny plik wideo oraz FFmpeg skonfigurowany w Jellyfin.");
        var config = new ProcessStartInfo(encoder)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "file,pipe",
            "-format_whitelist", "matroska,webm,mov,mp4,m4a,3gp,3g2,mj2,avi,mpegts" })
            config.ArgumentList.Add(arg);
        foreach (var arg in beforeInput) config.ArgumentList.Add(arg);
        config.ArgumentList.Add("-i");
        config.ArgumentList.Add(path);
        foreach (var arg in afterInput) config.ArgumentList.Add(arg);
        using var process = Process.Start(config) ?? throw new IOException("Nie uruchomiono FFmpeg.");
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        try
        {
            var bytes = await AssFontCopy.ReadBoundedAsync(process.StandardOutput.BaseStream, limit, token).ConfigureAwait(false);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidDataException("FFmpeg nie odczytał wybranej ścieżki.");
            return bytes;
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            }
        }
    }
}
