using Jellyfin.Plugin.AzureIllusion.State;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.AzureIllusion.Api;

[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("Plugins/PolskieNapisyAnime")]
public sealed class PluginApiController : ControllerBase
{
    public sealed record MappingPreviewRequest(string Path);
    public sealed record FontCopyRequest(string ReleaseId, string[] ApprovedFontHashes, Guid? MediaId = null, int? SubtitleIndex = null);
    public sealed record LivePlaybackRequest(Guid MediaId, string MediaSourceId, int SubtitleIndex, string Mode, bool HasVideoFonts);
    private static readonly SemaphoreSlim TimingGate = new(1, 1);
    private static readonly SemaphoreSlim LiveFontGate = new(1, 1);

    [HttpPost("mapping-preview")]
    public async Task<ActionResult> MappingPreview([FromBody] MappingPreviewRequest input,
        [FromServices] MediaBrowser.Controller.Library.ILibraryManager library,
        [FromServices] Matching.AniListResolver resolver, CancellationToken token)
    {
        var video = library.FindByPath(input.Path, false) as MediaBrowser.Controller.Entities.Video;
        if (video is null) return NotFound(new { message = "Nie znaleziono pliku w bibliotece Jellyfin." });
        var episode = video as MediaBrowser.Controller.Entities.TV.Episode;
        var request = new MediaBrowser.Controller.Subtitles.SubtitleSearchRequest
        {
            ContentType = episode is null ? MediaBrowser.Controller.Providers.VideoContentType.Movie : MediaBrowser.Controller.Providers.VideoContentType.Episode,
            MediaPath = video.Path, Name = video.Name, SeriesName = episode?.SeriesName,
            IndexNumber = video.IndexNumber, ParentIndexNumber = video.ParentIndexNumber,
            ProductionYear = video.ProductionYear, ProviderIds = video.ProviderIds,
        };
        var match = await resolver.ResolveAsync(request, token).ConfigureAwait(false);
        return Ok(new { series = episode?.SeriesName ?? video.Name, season = video.ParentIndexNumber, episode = video.IndexNumber,
            episodeEnd = episode?.IndexNumberEnd, match, multiEpisode = episode?.IndexNumberEnd > video.IndexNumber,
            message = episode?.IndexNumberEnd > video.IndexNumber ? "Plik obejmuje kilka odcinków; wymagany jest ręczny wybór napisów. Automat pozostawi go bez zmian."
                : match is { IsConfident: true } ? "Jednoznaczne dopasowanie. Podgląd nie pobiera plików." : "Brak pewnego dopasowania; automat pozostawi plik bez zmian." });
    }
    [HttpGet("configuration")]
    public async Task<ActionResult> ConfigurationSnapshot(CancellationToken token)
    {
        await Configuration.ConfigurationEdits.Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var configuration = Plugin.Instance!.Configuration;
            return Ok(new { configuration = System.Text.Json.JsonSerializer.SerializeToElement(configuration), revision = Configuration.ConfigurationEdits.Revision(configuration) });
        }
        finally { Configuration.ConfigurationEdits.Gate.Release(); }
    }

    [HttpPost("configuration")]
    public async Task<ActionResult> EditConfiguration([FromBody] Configuration.ConfigurationEdit edit, CancellationToken token)
    {
        await Configuration.ConfigurationEdits.Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var plugin = Plugin.Instance!;
            if (edit.Revision != Configuration.ConfigurationEdits.Revision(plugin.Configuration))
                return Conflict(new { message = "Ustawienia zmieniono w innej karcie. Twoje zmiany pozostają w formularzu. Otwórz ponownie panel przed zapisem." });
            var next = Configuration.ConfigurationEdits.Apply(plugin.Configuration, edit.Changes);
            plugin.UpdateConfiguration(next);
            return Ok(new { revision = Configuration.ConfigurationEdits.Revision(next) });
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or ArgumentException)
        { return BadRequest(new { message = ex.Message }); }
        finally { Configuration.ConfigurationEdits.Gate.Release(); }
    }

    [HttpGet("progress")]
    public ActionResult Progress() => Ok(ScheduledTasks.MaintenanceProgress.Current);

    [HttpGet("upgrade-backup")]
    public ActionResult UpgradeBackupStatus()
        => Ok(new { verifiedAtStartup = true, version = typeof(Plugin).Assembly.GetName().Version?.ToString(4), directory = Plugin.Instance!.UpgradeBackupDirectory });

    [HttpGet("reports")]
    public async Task<ActionResult> History(CancellationToken token)
        => Ok((await _reports.ReadHistoryAsync(token).ConfigureAwait(false)).Select(report => report with { Items = [] }));
    private readonly AzureIllusionApiClient _client;
    private readonly TaskReportStore _reports;
    private readonly DiagnosticEventStore _diagnostics;
    public PluginApiController(AzureIllusionApiClient client, TaskReportStore reports, DiagnosticEventStore diagnostics)
    {
        _client = client;
        _reports = reports;
        _diagnostics = diagnostics;
    }

    [HttpGet("status")]
    public async Task<ActionResult> Status(CancellationToken cancellationToken)
    {
        try { await _client.TestConnectionAsync(cancellationToken).ConfigureAwait(false); return Ok(new { ok = true, message = "Połączenie działa." }); }
        catch (AzureIllusionApiException exception) { return BadRequest(new { ok = false, message = FriendlyMessage(exception) }); }
        catch (TaskCanceledException) { return StatusCode(504, new { ok = false, message = "API nie odpowiedziało w ustawionym czasie." }); }
        catch (HttpRequestException) { return StatusCode(502, new { ok = false, message = "Nie można połączyć się z adresem API. Sprawdź adres, DNS i certyfikat TLS." }); }
    }

    [HttpGet("groups")]
    public async Task<ActionResult> Groups(CancellationToken cancellationToken)
    {
        try { return Ok(new { ok = true, items = await _client.GetGroupsAsync(cancellationToken).ConfigureAwait(false) }); }
        catch (Exception exception) when (exception is AzureIllusionApiException or HttpRequestException or TaskCanceledException) { return BadRequest(new { ok = false, message = exception.Message }); }
    }

    [HttpGet("languages")]
    public async Task<ActionResult> Languages(CancellationToken cancellationToken)
    {
        try { return Ok(new { ok = true, items = await _client.GetLanguagesAsync(cancellationToken).ConfigureAwait(false) }); }
        catch (Exception exception) when (exception is AzureIllusionApiException or HttpRequestException or TaskCanceledException) { return BadRequest(new { ok = false, message = exception.Message }); }
    }

    [HttpGet("subtitle-fonts")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult> SubtitleFonts([FromQuery] string releaseId, CancellationToken cancellationToken)
    {
        try { return Ok(await _client.GetSubtitleFontsAsync(releaseId.Trim(), cancellationToken).ConfigureAwait(false)); }
        catch (ArgumentException) { return BadRequest(new { message = "Wpisz poprawny identyfikator wydania napisów." }); }
        catch (AzureIllusionApiException exception) when (exception.StatusCode == 404)
        { return NotFound(new { message = "Nie znaleziono wydania lub serwer nie obsługuje podglądu czcionek." }); }
        catch (Exception exception) when (exception is AzureIllusionApiException or HttpRequestException or TaskCanceledException)
        { return StatusCode(502, new { message = "Nie udało się odczytać wymagań czcionek z AzureIllusion." }); }
    }

    [HttpGet("subtitle-fonts/local")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult> SubtitleFontLocal([FromQuery] Guid mediaId, [FromServices] ILibraryManager library,
        [FromServices] IMediaSourceManager sources, [FromServices] DownloadStateStore downloads, CancellationToken token)
    {
        if (library.GetItemById(mediaId) is not Video video || !Subtitles.SubtitleAudioTiming.IsLocalVideo(video.Path))
            return NotFound(new { message = "Nie znaleziono lokalnego filmu lub odcinka." });
        var records = await downloads.GetForMediaAsync(Subtitles.AzureIllusionSubtitleProvider.BuildMediaKeyFromPath(video.Path), video.Id, token).ConfigureAwait(false);
        var candidates = sources.GetMediaStreams(video.Id).Where(s => s.IsExternal && s.Type == MediaStreamType.Subtitle
            && string.Equals(s.Codec, "ass", StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.Index).Take(25).ToArray();
        var tracks = new List<object>();
        foreach (var track in candidates.Take(24))
        {
            try
            {
                var match = await Subtitles.LocalAssFontCopy.VerifyAsync(track, records, token).ConfigureAwait(false);
                if (match is null) continue;
                tracks.Add(new { match.Index, match.Record.ReleaseId, match.Record.Language, match.Record.GroupName,
                    fileName = Path.GetFileName(track.Path), copyFileName = Subtitles.LocalAssFontCopy.FileName(video.Path, match.Record) });
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        return Ok(new { video.Name, tracks, limited = candidates.Length > 24 });
    }

    [HttpPost("subtitle-fonts/copy")]
    [RequestSizeLimit(4096)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult> SubtitleFontCopy([FromBody] FontCopyRequest input, [FromServices] Subtitles.FontFileCache fontCache,
        [FromServices] ILibraryManager library, [FromServices] IMediaSourceManager sources, [FromServices] DownloadStateStore downloads,
        CancellationToken token)
    {
        try
        {
            var releaseId = input.ReleaseId.Trim();
            var filename = "napisy-z-czcionkami.ass";
            byte[]? local = null;
            if (input.MediaId.HasValue || input.SubtitleIndex.HasValue)
            {
                if (input.MediaId is not { } mediaId || input.SubtitleIndex is not int index || index < 0 ||
                    library.GetItemById(mediaId) is not Video video || !Subtitles.SubtitleAudioTiming.IsLocalVideo(video.Path))
                    return BadRequest(new { message = "Wybierz prawidłowy lokalny film i ścieżkę ASS." });
                var stream = sources.GetMediaStreams(video.Id).FirstOrDefault(s => s.Index == index && s.IsExternal);
                var records = await downloads.GetForMediaAsync(Subtitles.AzureIllusionSubtitleProvider.BuildMediaKeyFromPath(video.Path), video.Id, token).ConfigureAwait(false);
                var match = stream is null ? null : await Subtitles.LocalAssFontCopy.VerifyAsync(stream, records, token).ConfigureAwait(false);
                if (match is null || !string.Equals(match.Record.ReleaseId, releaseId, StringComparison.Ordinal))
                    return Conflict(new { message = "Ścieżka zmieniła się lub nie należy do wybranego wydania. Wczytaj ją ponownie." });
                local = match.Bytes;
                filename = Subtitles.LocalAssFontCopy.FileName(video.Path, match.Record);
            }
            var result = await Subtitles.AssFontCopy.PrepareAsync(_client, releaseId, input.ApprovedFontHashes, token, fontCache, local).ConfigureAwait(false);
            if (result.FontCount == 0)
                return Conflict(new { message = result.Status == "already-embedded"
                    ? "Oryginał ma już osadzone czcionki. Nie wprowadzono zmian."
                    : "Nie przygotowano bezpiecznej kopii. Oryginał pozostaje bez zmian." });
            Response.Headers["X-AzureIllusion-Embedded-Fonts"] = result.FontCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Response.Headers["X-AzureIllusion-Copy-Filename"] = Uri.EscapeDataString(filename);
            return File(result.Content, "application/octet-stream", filename);
        }
        catch (ArgumentException) { return BadRequest(new { message = "Nieprawidłowy identyfikator napisów." }); }
        catch (InvalidDataException ex) { return Conflict(new { message = ex.Message }); }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is AzureIllusionApiException or HttpRequestException or TaskCanceledException or IOException)
        { return StatusCode(502, new { message = "Nie udało się przygotować kopii z AzureIllusion." }); }
    }

    [HttpPost("subtitle-timing")]
    [RequestSizeLimit(11 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 5 * 1024 * 1024)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult> SubtitleTiming([FromForm] IFormFile subtitle, [FromForm] IFormFile? reference,
        [FromForm] string mode, [FromForm] int? offsetMs, CancellationToken token)
    {
        if (mode is not ("analyze" or "preview" or "copy") || (mode == "analyze" ? reference is null : !offsetMs.HasValue))
            return BadRequest(new { message = "Wybierz prawidłowy tryb i podaj plik referencyjny albo przesunięcie." });
        if (!await TimingGate.WaitAsync(0, token).ConfigureAwait(false))
            return Conflict(new { message = "Trwa inne sprawdzenie synchronizacji. Spróbuj za chwilę." });
        try
        {
            var format = Subtitles.SubtitleTimeAdjustment.FormatFromName(subtitle.FileName);
            var original = await ReadTimingUploadAsync(subtitle, token).ConfigureAwait(false);
            if (mode == "analyze")
            {
                var referenceFormat = Subtitles.SubtitleTimeAdjustment.FormatFromName(reference!.FileName);
                var target = await ReadTimingUploadAsync(reference, token).ConfigureAwait(false);
                return Ok(Subtitles.SubtitleTimeAdjustment.AnalyzeReference(original, format, target, referenceFormat));
            }
            var adjusted = Subtitles.SubtitleTimeAdjustment.Shift(original, format, offsetMs!.Value);
            if (mode == "preview")
                return Ok(new { adjusted.AppliedOffsetMs, adjusted.CueCount, adjusted.Samples });
            if (adjusted.AppliedOffsetMs == 0) return Conflict(new { message = "Przesunięcie wynosi zero. Nie tworzę drugiej kopii." });
            return File(adjusted.Content, "application/octet-stream", "napisy-z-korekta." + format);
        }
        catch (InvalidDataException ex) { return BadRequest(new { message = ex.Message }); }
        finally { TimingGate.Release(); }
    }

    private static async Task<byte[]> ReadTimingUploadAsync(IFormFile file, CancellationToken token)
    {
        if (file.Length is 0 or > Subtitles.SubtitleTimeAdjustment.MaximumBytes)
            throw new InvalidDataException("Plik przekracza limit 5 MiB albo jest pusty.");
        await using var stream = file.OpenReadStream();
        return await Subtitles.AssFontCopy.ReadBoundedAsync(stream, Subtitles.SubtitleTimeAdjustment.MaximumBytes, token).ConfigureAwait(false);
    }

    [HttpGet("subtitle-timing/audio-tracks")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public ActionResult AudioTimingTracks([FromQuery] Guid mediaId, [FromServices] ILibraryManager library,
        [FromServices] IMediaSourceManager sources)
    {
        var video = library.GetItemById(mediaId) as Video;
        if (video is null || !Subtitles.SubtitleAudioTiming.IsLocalVideo(video.Path))
            return NotFound(new { message = "Nie znaleziono lokalnego pliku wideo w bibliotece." });
        var streams = sources.GetMediaStreams(video.Id).Where(s => !s.IsExternal && s.Index >= 0).ToArray();
        return Ok(new { title = video.Name,
            tracks = streams.Where(s => s.Type == MediaStreamType.Audio).Select(s => new { s.Index, s.Language, s.Title, s.IsDefault }).ToArray(),
            subtitleTracks = streams.Where(s => s.Type == MediaStreamType.Subtitle && Subtitles.SubtitleAudioTiming.IsTextReference(s.Codec))
                .Select(s => new { s.Index, s.Language, s.Title, s.IsDefault }).ToArray() });
    }

    [HttpPost("subtitle-timing/audio")]
    [RequestSizeLimit(6 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 5 * 1024 * 1024)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult> SubtitleAudioTiming([FromForm] IFormFile subtitle, [FromForm] Guid mediaId, [FromForm] int streamIndex, [FromForm] string? referenceType,
        [FromServices] ILibraryManager library, [FromServices] IMediaSourceManager sources, [FromServices] IMediaEncoder encoder,
        CancellationToken token)
    {
        var video = library.GetItemById(mediaId) as Video;
        if (video is null || !Subtitles.SubtitleAudioTiming.IsLocalVideo(video.Path) || !System.IO.File.Exists(video.Path))
            return NotFound(new { message = "Nie znaleziono lokalnego pliku wideo w bibliotece." });
        if (referenceType is not (null or "audio" or "text"))
            return BadRequest(new { message = "Nieznany rodzaj odniesienia." });
        var useText = referenceType == "text";
        var streams = sources.GetMediaStreams(video.Id).Where(s => s.Index >= 0).OrderBy(s => s.Index).ToArray();
        var reference = streams.FirstOrDefault(s => !s.IsExternal && s.Index == streamIndex
            && (useText ? s.Type == MediaStreamType.Subtitle && Subtitles.SubtitleAudioTiming.IsTextReference(s.Codec) : s.Type == MediaStreamType.Audio));
        var inputStreamIndex = reference is null ? -1 : EncodingHelper.FindIndex(streams, reference);
        if (inputStreamIndex < 0)
            return BadRequest(new { message = "Wybierz wewnętrzną ścieżkę audio albo tekstową ścieżkę napisów tego wideo." });
        if (!await TimingGate.WaitAsync(0, token).ConfigureAwait(false))
            return Conflict(new { message = "Trwa inne sprawdzenie synchronizacji. Spróbuj za chwilę." });
        try
        {
            var format = Subtitles.SubtitleTimeAdjustment.FormatFromName(subtitle.FileName);
            var bytes = await ReadTimingUploadAsync(subtitle, token).ConfigureAwait(false);
            if (useText)
            {
                var matchingTrack = await Subtitles.SubtitleAudioTiming.ExtractTextReferenceAsync(encoder.EncoderPath ?? "", video.Path, inputStreamIndex, token).ConfigureAwait(false);
                var exact = Subtitles.SubtitleTimeAdjustment.AnalyzeReference(bytes, format, matchingTrack, "srt");
                if (exact.Status != "INSUFFICIENT") return Ok(exact);
                var comparison = Subtitles.SubtitleAudioTiming.CompareTimelines((video.RunTimeTicks ?? 0) / TimeSpan.TicksPerMillisecond,
                    Subtitles.SubtitleTimeAdjustment.SpeechIntervals(bytes, format),
                    Subtitles.SubtitleTimeAdjustment.SpeechIntervals(matchingTrack, "srt"));
                return Ok(comparison);
            }
            var intervals = Subtitles.SubtitleTimeAdjustment.SpeechIntervals(bytes, format);
            return Ok(await Subtitles.SubtitleAudioTiming.AnalyzeAsync(encoder.EncoderPath ?? "", video.Path, inputStreamIndex,
                (video.RunTimeTicks ?? 0) / TimeSpan.TicksPerMillisecond, intervals, token).ConfigureAwait(false));
        }
        catch (InvalidDataException ex) { return BadRequest(new { message = ex.Message }); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return StatusCode(504, new { message = "Analiza przekroczyła limit czasu. Nie zmieniono napisów." }); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        { return StatusCode(503, new { message = "Nie udało się uruchomić lokalnej analizy ścieżki." }); }
        finally { TimingGate.Release(); }
    }

    [HttpPost("live-subtitles")]
    [RequestSizeLimit(2048)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult> LiveSubtitles([FromBody] LivePlaybackRequest input, [FromServices] ILibraryManager library,
        [FromServices] IMediaSourceManager sources, [FromServices] IMediaEncoder encoder, [FromServices] DownloadStateStore downloads,
        [FromServices] Subtitles.FontFileCache fontCache,
        CancellationToken token)
    {
        if (input.Mode is not ("timing" or "fonts")) return BadRequest();
        // The first pilot supports only the base local version. Do not mix releases across versions.
        if (!Guid.TryParse(input.MediaSourceId, out var sourceId) || sourceId != input.MediaId ||
            library.GetItemById(input.MediaId) is not Video video || !Subtitles.SubtitleAudioTiming.IsLocalVideo(video.Path))
            return Ok(new { status = "unsupported-source" });
        var streams = sources.GetMediaStreams(video.Id).Where(s => s.Index >= 0).OrderBy(s => s.Index).ToArray();
        var active = streams.FirstOrDefault(s => s.Index == input.SubtitleIndex && s.IsExternal && s.Type == MediaStreamType.Subtitle);
        if (string.IsNullOrEmpty(active?.Path)) return Ok(new { status = "unmanaged" });
        var gate = input.Mode == "fonts" ? LiveFontGate : TimingGate;
        if (!await gate.WaitAsync(0, token).ConfigureAwait(false)) return Ok(new { status = "busy" });
        try
        {
            var records = await downloads.GetForMediaAsync(Subtitles.AzureIllusionSubtitleProvider.BuildMediaKeyFromPath(video.Path), video.Id, token).ConfigureAwait(false);
            var verified = await Subtitles.LiveSubtitlePlayback.FindVerifiedAsync(records, active.Path, token).ConfigureAwait(false);
            if (verified is not { } item) return Ok(new { status = "unmanaged-or-edited" });
            if (input.Mode == "fonts")
            {
                if (Subtitles.AssFontAttachment.Prepare(item.Bytes, []).Status == "already-embedded") return Ok(new { status = "already-embedded" });
                var approval = Environment.GetEnvironmentVariable("AZUREILLUSION_LIVE_FONT_SHA256");
                if (string.IsNullOrWhiteSpace(approval)) return Ok(new { status = "ok", fonts = Array.Empty<Subtitles.LiveFont>() });
                var attachments = sources.GetMediaAttachments(video.Id);
                if (input.HasVideoFonts && !attachments.Any(Subtitles.EmbeddedFontFaces.IsFont))
                    return Ok(new { status = "attachments-preferred" });
                var embedded = await Subtitles.EmbeddedFontFaces.InspectAsync(encoder.EncoderPath ?? "", video.Path, attachments, token).ConfigureAwait(false);
                if (embedded is null) return Ok(new { status = "attachments-preferred" });
                var fonts = await Subtitles.LiveSubtitlePlayback.FontsAsync(_client, item.Record,
                    approval, token, fontCache, embedded).ConfigureAwait(false);
                return Ok(new { status = "ok", fonts });
            }
            if (string.IsNullOrEmpty(active.Language)) return Ok(new { status = "no-reference" });
            var references = streams.Where(s => !s.IsExternal && s.Type == MediaStreamType.Subtitle
                && Subtitles.SubtitleAudioTiming.IsTextReference(s.Codec) && !s.IsForced
                && string.Equals(s.Language, active.Language, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (references.Length != 1) return Ok(new { status = "no-unique-reference" });
            // Jellyfin stream IDs also count sidecars; FFmpeg indexes only streams in the selected input.
            var inputStreamIndex = EncodingHelper.FindIndex(streams, references[0]);
            if (inputStreamIndex < 0) return Ok(new { status = "no-reference" });
            var subtitle = await Subtitles.SubtitleAudioTiming.ExtractTextReferenceAsync(encoder.EncoderPath ?? "", video.Path, inputStreamIndex, token).ConfigureAwait(false);
            var result = Subtitles.SubtitleTimeAdjustment.AnalyzeReference(item.Bytes, item.Record.Format!.ToLowerInvariant(), subtitle, "srt");
            return Ok(new { status = result.Status, offsetMs = result.Status == "CONSTANT_SHIFT" && Math.Abs(result.SuggestedOffsetMs ?? long.MaxValue) <= 4000 ? result.SuggestedOffsetMs : null });
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is InvalidDataException or IOException or UnauthorizedAccessException
            or AzureIllusionApiException or HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception)
        { return Ok(new { status = "not-available" }); }
        finally { gate.Release(); }
    }

    [HttpGet("reports/{taskKey}")]
    public async Task<ActionResult> LatestReport(string taskKey, CancellationToken cancellationToken)
    {
        var report = await _reports.ReadLatestAsync(taskKey, cancellationToken).ConfigureAwait(false);
        return report is null ? NotFound(new { ok = false, message = "Brak raportu dla tego zadania." }) : Ok(report);
    }

    [HttpGet("diagnostics")]
    public async Task<ActionResult> Diagnostics(CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await _diagnostics.ReadAsync(cancellationToken).ConfigureAwait(false);
            return Ok(snapshot);
        }
        catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return StatusCode(503, new { message = "Nie udało się odczytać diagnostyki dodatku. Sprawdź log Jellyfin." });
        }
    }

    [HttpGet("logo")]
    [AllowAnonymous]
    public ActionResult Logo()
    {
        var stream = typeof(PluginApiController).Assembly.GetManifestResourceStream("Jellyfin.Plugin.AzureIllusion.Assets.logo.png");
        return stream is null ? NotFound() : File(stream, "image/png");
    }

    private static string FriendlyMessage(AzureIllusionApiException exception) => exception.Code switch
    {
        "API_KEY_REQUIRED" or "API_KEY_INVALID" or "API_KEY_FORBIDDEN" => "Klucz API jest nieprawidłowy albo nieaktywny.",
        "API_MAINTENANCE" => "Publiczne API jest chwilowo wyłączone z powodu prac technicznych.",
        _ => exception.Message,
    };
}
