using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.AzureIllusion.Subtitles;

internal sealed record SubtitleTimeSample(string Position, long OriginalMs, long AdjustedMs);
internal sealed record SubtitleTimeAnalysis(string Status, long? SuggestedOffsetMs, int Anchors, IReadOnlyList<SubtitleTimeSample> Samples);
internal sealed record SubtitleTimePreview(byte[] Content, int AppliedOffsetMs, int CueCount, IReadOnlyList<SubtitleTimeSample> Samples);
internal sealed record SubtitleSpeechInterval(long StartMs, long EndMs);

internal static partial class SubtitleTimeAdjustment
{
    internal const int MaximumOffsetMs = 120_000;
    internal const int MaximumBytes = 5 * 1024 * 1024;
    private const int MaximumCues = 40_000;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private sealed record Cue(long Start, long End, int StartIndex, int StartLength, int EndIndex, int EndLength, string Text);
    private sealed record Anchor(long At, long Reference);

    [GeneratedRegex(@"^(?<start>[0-9]{2,3}:[0-9]{2}:[0-9]{2}[,.][0-9]{3})[ \t]+-->[ \t]+(?<end>[0-9]{2,3}:[0-9]{2}:[0-9]{2}[,.][0-9]{3})(?:[ \t]+[^\r\n]*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SrtTimeLine();
    [GeneratedRegex(@"^[0-9]{1,9}$", RegexOptions.CultureInvariant)]
    private static partial Regex CueNumber();
    [GeneratedRegex(@"^[0-9]{1,3}:[0-9]{2}:[0-9]{2}\.[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex AssTime();
    [GeneratedRegex(@"[^\r\n]*(?:\r\n|\n|\r|\z)", RegexOptions.CultureInvariant)]
    private static partial Regex Lines();
    [GeneratedRegex(@"\{[^}]*\}|<[^>]*>", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Styling();

    internal static string FormatFromName(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".ass" => "ass",
        ".srt" => "srt",
        _ => throw new InvalidDataException("Wybierz plik ASS albo SRT."),
    };

    internal static SubtitleTimePreview Shift(byte[] original, string format, int offset)
    {
        if (offset is < -MaximumOffsetMs or > MaximumOffsetMs)
            throw new InvalidDataException("Przesunięcie musi mieścić się w granicach ±120 sekund.");
        if (format == "ass") offset = (int)Math.Round(offset / 10.0, MidpointRounding.AwayFromZero) * 10;
        var (text, cues) = Parse(original, format);
        if (cues.Any(cue => cue.Start + offset < 0))
            throw new InvalidDataException("Przesunięcie przenosi co najmniej jedną kwestię przed początek wideo. Nie przycinam jej automatycznie.");
        var samples = Samples(cues.OrderBy(cue => cue.Start).Select(cue => new Anchor(cue.Start, cue.Start + offset)).ToArray());
        if (offset == 0) return new(original, 0, cues.Count, samples);
        var updated = new StringBuilder(text.Length + 128);
        var at = 0;
        foreach (var cue in cues)
        {
            updated.Append(text, at, cue.StartIndex - at);
            updated.Append(WriteTime(cue.Start + offset, format, text[cue.StartIndex + cue.StartLength - (format == "ass" ? 3 : 4)]));
            at = cue.StartIndex + cue.StartLength;
            updated.Append(text, at, cue.EndIndex - at);
            updated.Append(WriteTime(cue.End + offset, format, text[cue.EndIndex + cue.EndLength - (format == "ass" ? 3 : 4)]));
            at = cue.EndIndex + cue.EndLength;
        }
        updated.Append(text, at, text.Length - at);
        return new(Utf8.GetBytes(updated.ToString()), offset, cues.Count, samples);
    }

    internal static SubtitleTimeAnalysis AnalyzeReference(byte[] input, string format, byte[] reference, string referenceFormat)
    {
        var (_, source) = Parse(input, format);
        var (_, target) = Parse(reference, referenceFormat);
        var references = UniqueText(target);
        var candidates = UniqueText(source).Where(pair => references.ContainsKey(pair.Key))
            .Select(pair => new Anchor(pair.Value, references[pair.Key])).OrderBy(anchor => anchor.At).ToArray();
        SubtitleTimeAnalysis Inconclusive(string status) => new(status, null, candidates.Length, Samples(candidates));
        if (candidates.Length < 9 || candidates[^1].At - candidates[0].At < 60_000
            || candidates[^1].At - candidates[0].At < (source.Max(c => c.Start) - source.Min(c => c.Start)) * 0.65)
            return Inconclusive("INSUFFICIENT");
        if (candidates.Zip(candidates.Skip(1)).Any(pair => pair.First.Reference > pair.Second.Reference))
            return Inconclusive("DIFFERENT_EDIT");
        // Require independent evidence at the start, middle and end of the actual timeline.
        var first = source.Min(c => c.Start);
        var range = source.Max(c => c.Start) - first;
        var windows = candidates.GroupBy(anchor => Math.Min(2, (anchor.At - first) * 3 / Math.Max(1, range)))
            .OrderBy(window => window.Key).Select(window => window.ToArray()).ToArray();
        if (windows.Length != 3 || windows.Any(window => window.Length < 2)) return Inconclusive("INSUFFICIENT");
        var offsets = candidates.Select(anchor => anchor.Reference - anchor.At).ToArray();
        var median = Median(offsets);
        var local = windows.Select(window => Median(window.Select(anchor => anchor.Reference - anchor.At))).ToArray();
        if (local.Max() - local.Min() <= 180 && offsets.Count(value => Math.Abs(value - median) <= 180) * 10 >= offsets.Length * 9)
        {
            if (Math.Abs(median) > MaximumOffsetMs || source.Min(cue => cue.Start) + median < 0)
                return Inconclusive("OUT_OF_RANGE");
            if (Math.Abs(median) <= 80) return new("ALREADY_ALIGNED", null, candidates.Length, Samples(candidates));
            return new("CONSTANT_SHIFT", median, candidates.Length, Samples(candidates));
        }

        var firstWindow = windows[0];
        var lastWindow = windows[2];
        var a = Median(firstWindow.Select(anchor => anchor.At));
        var b = Median(lastWindow.Select(anchor => anchor.At));
        var rate = b > a ? (local[2] - local[0]) / (double)(b - a) : 0;
        var explained = candidates.Count(anchor => Math.Abs(anchor.Reference - anchor.At - (local[0] + (anchor.At - a) * rate)) <= 200);
        return Inconclusive(Math.Abs(rate) is >= 0.0001 and <= 0.06 && explained * 10 >= candidates.Length * 9 ? "POSSIBLE_DRIFT" : "DIFFERENT_EDIT");
    }

    internal static IReadOnlyList<SubtitleSpeechInterval> SpeechIntervals(byte[] input, string format)
    {
        var (_, cues) = Parse(input, format);
        return cues.Where(cue => cue.End - cue.Start is >= 250 and <= 8000
                && !cue.Text.Contains("\\k", StringComparison.OrdinalIgnoreCase)
                && !cue.Text.Contains("\\p", StringComparison.OrdinalIgnoreCase)
                && !cue.Text.Contains('♪') && Normalize(cue.Text).Length >= 8)
            .Select(cue => new SubtitleSpeechInterval(cue.Start, cue.End)).OrderBy(cue => cue.StartMs).ToArray();
    }

    private static Dictionary<string, long> UniqueText(IEnumerable<Cue> cues)
        => cues.Select(c => (Key: Normalize(c.Text), c.Start)).Where(x => x.Key.Length is >= 12 and <= 250)
            .GroupBy(x => x.Key, StringComparer.Ordinal).Where(group => group.Take(2).Count() == 1)
            .ToDictionary(group => group.Key, group => group.First().Start, StringComparer.Ordinal);

    private static string Normalize(string input)
    {
        var plain = Styling().Replace(input.Replace("\\N", " ", StringComparison.OrdinalIgnoreCase).Replace("\\h", " ", StringComparison.OrdinalIgnoreCase), " ");
        return string.Concat(plain.Normalize().Where(char.IsLetterOrDigit)).ToLowerInvariant();
    }

    private static long Median(IEnumerable<long> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    private static SubtitleTimeSample[] Samples(Anchor[] anchors)
        => anchors.Length == 0 ? [] : new[] { (0, "Początek"), (anchors.Length / 2, "Środek"), (anchors.Length - 1, "Koniec") }
            .DistinctBy(x => x.Item1).Select(x => new SubtitleTimeSample(x.Item2, anchors[x.Item1].At, anchors[x.Item1].Reference)).ToArray();

    private static (string Text, List<Cue> Cues) Parse(byte[] bytes, string format)
    {
        if (bytes.Length is 0 or > MaximumBytes) throw new InvalidDataException("Plik napisów musi mieć od 1 bajtu do 5 MiB.");
        string text;
        try { text = Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { throw new InvalidDataException("Zapisz napisy jako UTF‑8 przed korektą czasu."); }
        if (text.Contains('\0')) throw new InvalidDataException("Nieprawidłowa zawartość pliku napisów.");
        var cues = format switch { "ass" => ParseAss(text), "srt" => ParseSrt(text), _ => throw new InvalidDataException("Wybierz plik ASS albo SRT.") };
        if (cues.Count is 0 or > MaximumCues) throw new InvalidDataException("Nie wykryto poprawnych kwestii lub przekroczono ich limit.");
        return (text, cues);
    }

    private static List<Cue> ParseSrt(string text)
    {
        var output = new List<Cue>();
        var block = new List<(string Value, int Index)>();
        void Flush()
        {
            if (block.Count == 0) return;
            if (block.Count < 3 || !CueNumber().IsMatch(block[0].Value))
                throw new InvalidDataException("Nie rozpoznano numeracji bloku SRT.");
            var (line, index) = block[1];
            var match = SrtTimeLine().Match(line);
            if (!match.Success) throw new InvalidDataException("Nie rozpoznano znaczników czasu SRT.");
            var a = match.Groups["start"];
            var b = match.Groups["end"];
            output.Add(Validate(new(ReadTime(a.Value), ReadTime(b.Value), index + a.Index, a.Length, index + b.Index, b.Length,
                string.Join(' ', block.Skip(2).Select(item => item.Value)))));
            block.Clear();
        }
        var readLines = 0;
        foreach (Match line in Lines().Matches(text))
        {
            if (++readLines > 180_000) throw new InvalidDataException("Przekroczono limit wierszy SRT.");
            var value = line.Value.TrimEnd('\r', '\n');
            if (line.Index == 0) value = value.TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(value)) Flush(); else block.Add((value, line.Index));
            if (output.Count > MaximumCues) break;
        }
        Flush();
        return output;
    }

    private static List<Cue> ParseAss(string text)
    {
        if (!text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith("[Script Info]", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Nie znaleziono nagłówka ASS.");
        var output = new List<Cue>();
        bool events = false;
        var readLines = 0;
        int startColumn = -1, endColumn = -1, textColumn = -1;
        foreach (Match line in Lines().Matches(text))
        {
            if (++readLines > 180_000) throw new InvalidDataException("Przekroczono limit wierszy ASS.");
            var raw = line.Value.TrimEnd('\r', '\n');
            var trimmed = raw.Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                events = trimmed.Equals("[Events]", StringComparison.OrdinalIgnoreCase);
                startColumn = endColumn = textColumn = -1;
                continue;
            }
            if (!events) continue;
            if (trimmed.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
            {
                var fields = trimmed[7..].Split(',').Select(s => s.Trim()).ToArray();
                startColumn = Array.FindIndex(fields, field => field.Equals("Start", StringComparison.OrdinalIgnoreCase));
                endColumn = Array.FindIndex(fields, field => field.Equals("End", StringComparison.OrdinalIgnoreCase));
                textColumn = fields[^1].Equals("Text", StringComparison.OrdinalIgnoreCase) ? fields.Length - 1 : -1;
                continue;
            }
            if (!trimmed.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase)) continue;
            if (startColumn < 0 || endColumn <= startColumn || textColumn <= endColumn)
                throw new InvalidDataException("Nie rozpoznano kolumn czasu i tekstu ASS.");
            var start = raw.IndexOf(':') + 1;
            (string Value, int Start) a = default, b = default;
            for (var column = 0; column < textColumn; column++)
            {
                var comma = raw.IndexOf(',', start);
                if (comma < 0) throw new InvalidDataException("Niepełny wiersz Dialogue w ASS.");
                if (column == startColumn || column == endColumn)
                {
                    var value = raw[start..comma].Trim();
                    var field = (value, line.Index + start + raw[start..comma].IndexOf(value, StringComparison.Ordinal));
                    if (column == startColumn) a = field; else b = field;
                }
                start = comma + 1;
            }
            if (a.Value is null || b.Value is null || !AssTime().IsMatch(a.Value) || !AssTime().IsMatch(b.Value))
                throw new InvalidDataException("Nie rozpoznano znaczników czasu ASS.");
            output.Add(Validate(new(ReadTime(a.Value), ReadTime(b.Value), a.Start, a.Value.Length, b.Start, b.Value.Length, raw[start..])));
            if (output.Count > MaximumCues) break;
        }
        return output;
    }

    private static Cue Validate(Cue cue)
    {
        if (cue.End <= cue.Start) throw new InvalidDataException("Wykryto kwestię bez dodatniego czasu trwania.");
        return cue;
    }

    private static long ReadTime(string stamp)
    {
        var parts = stamp.Split(':', '.', ',');
        var h = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var m = int.Parse(parts[1], CultureInfo.InvariantCulture);
        var s = int.Parse(parts[2], CultureInfo.InvariantCulture);
        if (m >= 60 || s >= 60) throw new InvalidDataException("Nieprawidłowe minuty lub sekundy w napisach.");
        return h * 3_600_000L + m * 60_000 + s * 1000 + int.Parse(parts[3], CultureInfo.InvariantCulture) * (parts[3].Length == 2 ? 10 : 1);
    }

    private static string WriteTime(long milliseconds, string format, char separator)
    {
        var h = milliseconds / 3_600_000;
        var m = milliseconds / 60_000 % 60;
        var s = milliseconds / 1000 % 60;
        return format == "ass"
            ? FormattableString.Invariant($"{h}:{m:00}:{s:00}.{milliseconds % 1000 / 10:00}")
            : FormattableString.Invariant($"{h:00}:{m:00}:{s:00}{separator}{milliseconds % 1000:000}");
    }
}
