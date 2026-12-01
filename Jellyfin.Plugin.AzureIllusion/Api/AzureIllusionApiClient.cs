using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Jellyfin.Plugin.AzureIllusion.Configuration;
using Jellyfin.Plugin.AzureIllusion.State;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AzureIllusion.Api;

/// <summary>
/// Typowany klient publicznego API AzureIllusion.
/// </summary>
public sealed class AzureIllusionApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _httpClient;
    private readonly ApiRequestGate _requestGate;
    private readonly DiagnosticEventStore _diagnostics;
    private readonly ILogger<AzureIllusionApiClient> _logger;
    private readonly PluginConfiguration? _configurationOverride;

    /// <summary>Inicjalizuje klienta.</summary>
    public AzureIllusionApiClient(HttpClient httpClient, ApiRequestGate requestGate, DiagnosticEventStore diagnostics, ILogger<AzureIllusionApiClient> logger)
    {
        _httpClient = httpClient;
        _requestGate = requestGate;
        _diagnostics = diagnostics;
        _logger = logger;
    }

    internal AzureIllusionApiClient(HttpClient httpClient, ApiRequestGate requestGate, DiagnosticEventStore diagnostics,
        ILogger<AzureIllusionApiClient> logger, PluginConfiguration configuration)
        : this(httpClient, requestGate, diagnostics, logger) => _configurationOverride = configuration;

    /// <summary>Sprawdza połączenie i klucz API.</summary>
    public async Task TestConnectionAsync(CancellationToken cancellationToken)
    {
        _ = await GetAsync<JsonElement>("/api/public/v1/health", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Pobiera grupy dostępne przez API.</summary>
    public async Task<IReadOnlyList<GroupItem>> GetGroupsAsync(CancellationToken cancellationToken)
    {
        var groups = new List<GroupItem>();
        for (var page = 1; page <= 100; page++)
        {
            var result = await GetAsync<PagedResult<GroupItem>>(
                $"/api/public/v1/groups?limit=100&page={page}",
                cancellationToken).ConfigureAwait(false);
            groups.AddRange(result.Items);
            if (page >= result.TotalPages)
            {
                break;
            }
        }

        return groups
            .DistinctBy(group => group.Slug, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public async Task<IReadOnlyList<LanguageItem>> GetLanguagesAsync(CancellationToken cancellationToken)
    {
        return await GetAsync<IReadOnlyList<LanguageItem>>("/api/public/v1/languages", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Wyszukuje anime po tytule i opcjonalnym roku.</summary>
    public async Task<IReadOnlyList<AnimeItem>> SearchAnimeAsync(string title, int? year, CancellationToken cancellationToken)
    {
        var query = new List<KeyValuePair<string, string?>>
        {
            new("q", title),
            new("limit", "100"),
        };
        if (year.HasValue)
        {
            query.Add(new("year", year.Value.ToString(CultureInfo.InvariantCulture)));
        }

        var result = await GetAsync<PagedResult<AnimeItem>>(BuildPath("/api/public/v1/anime", query), cancellationToken).ConfigureAwait(false);
        // A truncated page is not sufficient evidence for an unambiguous match.
        if (result.TotalPages > 10) return [];
        var items = new List<AnimeItem>(result.Items);
        for (var page = 2; page <= result.TotalPages; page++)
        {
            var next = await GetAsync<PagedResult<AnimeItem>>(BuildPath("/api/public/v1/anime",
                query.Append(new("page", page.ToString(CultureInfo.InvariantCulture)))), cancellationToken).ConfigureAwait(false);
            if (next.Total != result.Total || next.TotalPages != result.TotalPages)
                throw new InvalidDataException("Katalog zmienił się podczas dopasowania; wybór został przerwany.");
            items.AddRange(next.Items);
        }
        if (items.Count != result.Total || items.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != result.Total)
            throw new InvalidDataException("Niepełna lista kandydatów anime; wybór został przerwany.");
        return items;
    }

    /// <summary>Wyszukuje wydania napisów dla AniList ID.</summary>
    public async Task<AnimeItem?> ResolveIdentifierAsync(string provider, string identifier, CancellationToken cancellationToken)
    {
        var result = await GetAsync<PagedResult<AnimeItem>>(
            BuildPath("/api/public/v1/anime", [new(provider, identifier), new("limit", "100")]), cancellationToken).ConfigureAwait(false);
        // Older servers ignore unknown filters. Never trust an unverified result.
        var exact = result.Items.Where(item => provider switch
        {
            "malId" => item.MalId?.ToString(CultureInfo.InvariantCulture) == identifier,
            "anidbId" => item.AniDbId == identifier,
            "kitsuId" => item.KitsuId == identifier,
            "anilistId" => item.AniListId == identifier,
            _ => false,
        }).ToArray();
        return result.Total == 1 && exact.Length == 1 ? exact[0] : null;
    }

    /// <summary>Wyszukuje wydania napisów dla AniList ID.</summary>
    public async Task<SubtitleSearchResult> SearchSubtitlesAsync(SubtitleQuery query, CancellationToken cancellationToken)
    {
        var values = new List<KeyValuePair<string, string?>>
        {
            new("anilistId", query.AniListId),
            new("verified", query.VerifiedOnly ? "true" : "false"),
            new("minRating", query.MinimumRating.ToString(CultureInfo.InvariantCulture)),
            new("limit", query.Limit.ToString(CultureInfo.InvariantCulture)),
            new("format", "ASS,SRT"),
        };
        if (query.Season.HasValue)
        {
            values.Add(new("season", query.Season.Value.ToString(CultureInfo.InvariantCulture)));
        }

        if (query.Episode.HasValue)
        {
            values.Add(new("episode", query.Episode.Value.ToString(CultureInfo.InvariantCulture)));
        }

        if (query.Languages.Count > 0)
        {
            values.Add(new("language", string.Join(',', query.Languages)));
        }

        if (query.Groups.Count > 0)
        {
            values.Add(new("group", string.Join(',', query.Groups)));
        }

        if (query.SourceFamily is not null) values.Add(new("source_family", query.SourceFamily));
        if (query.Karaoke is not null) values.Add(new("karaoke", query.Karaoke));
        if (query.VideoFilename is not null) values.Add(new("video_filename", query.VideoFilename));
        return await GetAsync<SubtitleSearchResult>(BuildPath("/api/public/v1/subtitles/search", values), cancellationToken).ConfigureAwait(false);
    }

    public async Task<SubtitleFontReport> GetSubtitleFontsAsync(string releaseId, CancellationToken cancellationToken)
    {
        if (releaseId.Length is < 1 or > 200 || releaseId.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not '_' and not '-'))
            throw new ArgumentException("Nieprawidłowy identyfikator wydania.", nameof(releaseId));

        var report = await GetAsync<SubtitleFontReport>($"/api/public/v1/subtitles/{Uri.EscapeDataString(releaseId)}/fonts", cancellationToken).ConfigureAwait(false);
        if (report.ReleaseId != releaseId || report.Requirements is null)
            throw new AzureIllusionApiException("API zwróciło nieprawidłowy raport czcionek.");
        return report;
    }

    internal async Task<byte[]> DownloadFontBundleForCopyAsync(string releaseId, CancellationToken token)
    {
        using var request = CreateRequest(HttpMethod.Get, $"/api/public/v1/subtitles/{Uri.EscapeDataString(releaseId)}/fonts/download?preview=1");
        using var response = await SendWithRetryAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) await ThrowApiErrorAsync(response, token).ConfigureAwait(false);
        const int zippedLimit = 12 * 1024 * 1024;
        if (response.Content.Headers.ContentLength > zippedLimit) throw new InvalidDataException("Paczka czcionek za duża do tego podglądu.");
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(GetConfiguration().RequestTimeoutSeconds, 5, 120)));
        return await Subtitles.AssFontCopy.ReadBoundedAsync(stream, zippedLimit, timeout.Token).ConfigureAwait(false);
    }

    /// <summary>Sprawdza wersje wielu wydań jednym żądaniem.</summary>
    public async Task<IReadOnlyList<SubtitleRevisionItem>> GetSubtitleRevisionsAsync(
        IReadOnlyList<string> releaseIds,
        CancellationToken cancellationToken)
    {
        var normalized = releaseIds
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (normalized.Length is < 1 or > 250)
        {
            throw new ArgumentOutOfRangeException(nameof(releaseIds), "Jedno zapytanie może zawierać od 1 do 250 wydań.");
        }

        var result = await PostAsync<SubtitleRevisionBatch>(
            "/api/public/v1/subtitles/revisions",
            new SubtitleRevisionBatchRequest(normalized),
            cancellationToken).ConfigureAwait(false);
        return result.Items;
    }

    /// <summary>Pobiera plik napisów.</summary>
    public async Task<Stream> DownloadSubtitleAsync(string releaseId, CancellationToken cancellationToken)
    {
        var request = CreateRequest(HttpMethod.Get, BuildPath(
            "/api/public/v1/subtitles/file",
            [new("type", "subtitle"), new("id", releaseId)]));
        var response = await SendWithRetryAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            await ThrowApiErrorAsync(response, cancellationToken).ConfigureAwait(false);
        }

        var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return new ResponseOwnedStream(source, response, GetConfiguration().RequestTimeoutSeconds);
    }

    internal static string DiagnosticRequestPath(Uri? requestUri)
        => requestUri?.AbsolutePath ?? "/";

    private static string BuildPath(string path, IEnumerable<KeyValuePair<string, string?>> values)
    {
        var query = string.Join(
            '&',
            values
                .Where(item => !string.IsNullOrWhiteSpace(item.Value))
                .Select(item => $"{Uri.EscapeDataString(item.Key)}={Uri.EscapeDataString(item.Value!)}"));
        return string.IsNullOrEmpty(query) ? path : $"{path}?{query}";
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, path);
        using var response = await SendWithRetryAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            await ThrowApiErrorAsync(response, cancellationToken).ConfigureAwait(false);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var bodyTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bodyTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(GetConfiguration().RequestTimeoutSeconds, 5, 120)));
        var envelope = await ReadEnvelopeAsync<T>(stream, bodyTimeout.Token, cancellationToken).ConfigureAwait(false);
        if (envelope?.Ok != true || envelope.Data is null)
        {
            throw new AzureIllusionApiException(envelope?.Error?.Message ?? "API AzureIllusion zwróciło niepełną odpowiedź.", envelope?.Error?.Code);
        }

        return envelope.Data;
    }

    private async Task<T> PostAsync<T>(string path, object payload, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Post, path);
        request.Content = new StringContent(
            JsonSerializer.Serialize(payload, JsonOptions),
            System.Text.Encoding.UTF8,
            "application/json");
        using var response = await SendWithRetryAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            await ThrowApiErrorAsync(response, cancellationToken).ConfigureAwait(false);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var bodyTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bodyTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(GetConfiguration().RequestTimeoutSeconds, 5, 120)));
        var envelope = await ReadEnvelopeAsync<T>(stream, bodyTimeout.Token, cancellationToken).ConfigureAwait(false);
        if (envelope?.Ok != true || envelope.Data is null)
        {
            throw new AzureIllusionApiException(envelope?.Error?.Message ?? "API AzureIllusion zwróciło niepełną odpowiedź.", envelope?.Error?.Code);
        }

        return envelope.Data;
    }

    private static async Task<ApiEnvelope<T>?> ReadEnvelopeAsync<T>(Stream stream, CancellationToken readToken, CancellationToken callerToken)
    {
        try { return await JsonSerializer.DeserializeAsync<ApiEnvelope<T>>(stream, JsonOptions, readToken).ConfigureAwait(false); }
        catch (OperationCanceledException exception) when (!callerToken.IsCancellationRequested)
        { throw new AzureIllusionApiException("Przekroczono czas odczytu odpowiedzi API.", "API_TIMEOUT", exception); }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var configuration = GetConfiguration();
        var baseUri = ValidateBaseUri(configuration.ApiBaseUrl);
        var request = new HttpRequestMessage(method, new Uri(baseUri, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", configuration.ApiKey.Trim());
        return request;
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(
        HttpRequestMessage request,
        HttpCompletionOption completionOption,
        CancellationToken cancellationToken)
    {
        var configuration = GetConfiguration();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await _requestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            using var copy = await CloneRequestAsync(request, cancellationToken).ConfigureAwait(false);
            using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(configuration.RequestTimeoutSeconds, 5, 120)));
            try
            {
                var stopwatch = Stopwatch.StartNew();
                var response = await _httpClient.SendAsync(copy, completionOption, attemptTimeout.Token).ConfigureAwait(false);
                stopwatch.Stop();
                TaskOperationMetrics.Api(stopwatch.ElapsedMilliseconds);
                if (configuration.EnableDiagnosticLogging)
                {
                    _logger.LogInformation(
                        "Polskie Napisy Anime [diagnostyka]: API {Method} {Path} odpowiedziało HTTP {StatusCode}; próba {Attempt}/3; czas {ElapsedMilliseconds} ms.",
                        copy.Method.Method,
                        DiagnosticRequestPath(copy.RequestUri),
                        (int)response.StatusCode,
                        attempt + 1,
                        stopwatch.ElapsedMilliseconds);
                }
                if (response.StatusCode != HttpStatusCode.TooManyRequests && (int)response.StatusCode < 500)
                {
                    return response;
                }

                var rateLimited = response.StatusCode == HttpStatusCode.TooManyRequests;
                var delay = rateLimited && response.Headers.RetryAfter is null
                    ? TimeSpan.FromSeconds(30)
                    : RetryDelay(response, attempt);
                if (rateLimited)
                {
                    await _diagnostics.TryRecordAsync(
                        "warning",
                        "API_RATE_LIMIT",
                        "WebSubs ograniczył liczbę zapytań; dodatek odczeka zgodnie z Retry-After.",
                        null,
                        cancellationToken).ConfigureAwait(false);
                    await _requestGate.ApplyRetryAfterAsync(delay, cancellationToken).ConfigureAwait(false);
                }

                if (attempt == 2)
                {
                    return response;
                }

                _logger.LogWarning(
                    "AzureIllusion API zwróciło HTTP {StatusCode}; ponowienie {Attempt}/3 za {DelaySeconds:0.0}s.",
                    (int)response.StatusCode,
                    attempt + 2,
                    delay.TotalSeconds);
                response.Dispose();
                if (!rateLimited)
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (HttpRequestException exception) when (attempt < 2)
            {
                _logger.LogWarning(exception, "Przejściowy błąd połączenia z AzureIllusion (próba {Attempt}/3).", attempt + 1);
                await Task.Delay(TimeSpan.FromMilliseconds(350 * Math.Pow(2, attempt)), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && attempt < 2)
            {
                _logger.LogWarning(exception, "Zapytanie AzureIllusion przekroczyło limit czasu (próba {Attempt}/3).", attempt + 1);
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                throw new AzureIllusionApiException("Zapytanie API przekroczyło limit czasu po trzech próbach.", "API_TIMEOUT", exception);
            }
        }

        throw new AzureIllusionApiException("Nie udało się połączyć z API AzureIllusion.");
    }

    internal static TimeSpan RetryDelay(HttpResponseMessage response, int attempt)
    {
        var retryAfter = response.Headers.RetryAfter;
        var delay = retryAfter?.Delta
            ?? (retryAfter?.Date - DateTimeOffset.UtcNow)
            ?? TimeSpan.FromMilliseconds(350 * Math.Pow(2, attempt));
        return delay > TimeSpan.Zero ? delay : TimeSpan.FromMilliseconds(100);
    }

    private static async Task<HttpRequestMessage> CloneRequestAsync(HttpRequestMessage source, CancellationToken cancellationToken)
    {
        var clone = new HttpRequestMessage(source.Method, source.RequestUri);
        foreach (var header in source.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (source.Content is not null)
        {
            var bytes = await source.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            clone.Content = new ByteArrayContent(bytes);
            foreach (var header in source.Content.Headers)
            {
                clone.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        return clone;
    }

    internal static async Task ThrowApiErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var error = await JsonSerializer.DeserializeAsync<ApiEnvelope<JsonElement>>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            throw new AzureIllusionApiException(
                error?.Error?.Message ?? $"API AzureIllusion zwróciło HTTP {(int)response.StatusCode}.",
                error?.Error?.Code, statusCode: (int)response.StatusCode);
        }
        catch (JsonException exception)
        {
            throw new AzureIllusionApiException($"API AzureIllusion zwróciło HTTP {(int)response.StatusCode}.", innerException: exception, statusCode: (int)response.StatusCode);
        }
    }

    private PluginConfiguration GetConfiguration()
    {
        var configuration = _configurationOverride ?? Plugin.Instance?.Configuration ?? throw new AzureIllusionApiException("Wtyczka AzureIllusion nie została zainicjalizowana.");
        if (string.IsNullOrWhiteSpace(configuration.ApiKey))
        {
            throw new AzureIllusionApiException("W konfiguracji wtyczki brakuje klucza API.");
        }

        return configuration;
    }

    private static Uri ValidateBaseUri(string value)
    {
        if (!Uri.TryCreate(value.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri))
        {
            throw new AzureIllusionApiException("Adres API AzureIllusion jest nieprawidłowy.");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) && !uri.IsLoopback)
        {
            throw new AzureIllusionApiException("Poza adresem lokalnym API musi używać HTTPS.");
        }

        return uri;
    }

    private sealed class ResponseOwnedStream : Stream
    {
        private readonly Stream _inner;
        private readonly HttpResponseMessage _response;
        private readonly CancellationTokenSource _bodyTimeout = new();

        public ResponseOwnedStream(Stream inner, HttpResponseMessage response, int timeoutSeconds)
        {
            _inner = inner;
            _response = response;
            _bodyTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 5, 120)));
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _bodyTimeout.Token);
            try { return await _inner.ReadAsync(buffer, linked.Token).ConfigureAwait(false); }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            { throw new AzureIllusionApiException("Przekroczono czas pobierania pliku.", "API_TIMEOUT", exception); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
                _response.Dispose();
                _bodyTimeout.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await _inner.DisposeAsync().ConfigureAwait(false);
            _response.Dispose();
            _bodyTimeout.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
