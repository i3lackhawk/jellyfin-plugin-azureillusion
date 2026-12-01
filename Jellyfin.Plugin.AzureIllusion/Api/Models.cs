using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.AzureIllusion.Api;

/// <summary>Otoczka poprawnej odpowiedzi publicznego API.</summary>
/// <typeparam name="T">Typ danych.</typeparam>
public sealed record ApiEnvelope<T>(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("data")] T? Data,
    [property: JsonPropertyName("error")] ApiError? Error);

/// <summary>Błąd publicznego API.</summary>
public sealed record ApiError(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message);

/// <summary>Stronicowana lista.</summary>
/// <typeparam name="T">Typ elementu.</typeparam>
public sealed record PagedResult<T>(
    [property: JsonPropertyName("items")] IReadOnlyList<T> Items,
    [property: JsonPropertyName("page")] int Page,
    [property: JsonPropertyName("limit")] int Limit,
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("totalPages")] int TotalPages);

/// <summary>Tytuły anime.</summary>
public sealed record AnimeTitles(
    [property: JsonPropertyName("romaji")] string Romaji,
    [property: JsonPropertyName("english")] string? English,
    [property: JsonPropertyName("native")] string? Native);

/// <summary>Anime zwrócone przez API.</summary>
public sealed record AnimeItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("slug")] string Slug,
    [property: JsonPropertyName("anilistId")] string? AniListId,
    [property: JsonPropertyName("title")] AnimeTitles Title,
    [property: JsonPropertyName("format")] string? Format,
    [property: JsonPropertyName("year")] int? Year,
    [property: JsonPropertyName("episodes")] int? Episodes,
    [property: JsonPropertyName("posterUrl")] string? PosterUrl)
{
    /// <summary>Alternative titles returned by newer API versions.</summary>
    [JsonPropertyName("aliases")]
    public IReadOnlyList<string> Aliases { get; init; } = [];

    [JsonPropertyName("malId")]
    public long? MalId { get; init; }
    [JsonPropertyName("anidbId")]
    public string? AniDbId { get; init; }
    [JsonPropertyName("kitsuId")]
    public string? KitsuId { get; init; }
}

/// <summary>Grupa tłumaczeniowa.</summary>
public sealed record GroupItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("slug")] string Slug,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("logoUrl")] string? LogoUrl,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("progress")] IReadOnlyList<SubtitleGroupProgress>? Progress = null);

public sealed record SubtitleGroupProgress(
    [property: JsonPropertyName("translatedEpisodes")] int TranslatedEpisodes,
    [property: JsonPropertyName("totalEpisodes")] int? TotalEpisodes);

public sealed record LanguageItem(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("nativeName")] string? NativeName);

/// <summary>Anime powiązane z wynikami napisów.</summary>
public sealed record SubtitleAnime(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("slug")] string Slug,
    [property: JsonPropertyName("anilistId")] string AniListId,
    [property: JsonPropertyName("title")] AnimeTitles Title,
    [property: JsonPropertyName("year")] int? Year,
    [property: JsonPropertyName("format")] string? Format,
    [property: JsonPropertyName("episodes")] int? Episodes);

/// <summary>Sezon wydania.</summary>
public sealed record SubtitleSeason(
    [property: JsonPropertyName("number")] double Number,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("title")] string? Title);

/// <summary>Odcinek wydania.</summary>
public sealed record SubtitleEpisode(
    [property: JsonPropertyName("number")] double Number,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("index")] double Index,
    [property: JsonPropertyName("title")] string? Title);

/// <summary>Ocena jakości.</summary>
public sealed record SubtitleRating(
    [property: JsonPropertyName("average")] double Average,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("translation")] double Translation,
    [property: JsonPropertyName("synchronization")] double Synchronization,
    [property: JsonPropertyName("styling")] double Styling);

/// <summary>Wydanie napisów.</summary>
public sealed record SubtitleRelease(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("rank")] int Rank,
    [property: JsonPropertyName("season")] SubtitleSeason? Season,
    [property: JsonPropertyName("episode")] SubtitleEpisode? Episode,
    [property: JsonPropertyName("group")] GroupItem? Group,
    [property: JsonPropertyName("language")] string Language,
    [property: JsonPropertyName("format")] string Format,
    [property: JsonPropertyName("filename")] string Filename,
    [property: JsonPropertyName("sizeBytes")] long SizeBytes,
    [property: JsonPropertyName("checksumSha256")] string? ChecksumSha256,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("isVerified")] bool IsVerified,
    [property: JsonPropertyName("isRecommended")] bool IsRecommended,
    [property: JsonPropertyName("rating")] SubtitleRating Rating,
    [property: JsonPropertyName("downloads")] int Downloads,
    [property: JsonPropertyName("publishedAt")] DateTimeOffset PublishedAt,
    [property: JsonPropertyName("downloadUrl")] string DownloadUrl,
    [property: JsonPropertyName("release_variants")] IReadOnlyList<SubtitleEditionVariant>? ReleaseVariants = null,
    [property: JsonPropertyName("edition_features")] SubtitleEditionFeatures? EditionFeatures = null,
    [property: JsonPropertyName("author")] string? Translator = null,
    [property: JsonPropertyName("video_match")] SubtitleVideoMatch? VideoMatch = null,
    [property: JsonPropertyName("episodeNumbers")] IReadOnlyList<double>? EpisodeNumbers = null);

public sealed record SubtitleEditionVariant(
    [property: JsonPropertyName("source_family")] string? SourceFamily,
    [property: JsonPropertyName("resolution")] string? Resolution,
    [property: JsonPropertyName("release_group")] string? VideoReleaseGroup = null);

public sealed record SubtitleEditionFeatures(
    [property: JsonPropertyName("karaoke")] string? Karaoke,
    [property: JsonPropertyName("contentScope")] string? ContentScope = null,
    [property: JsonPropertyName("revisions")] IReadOnlyList<string>? Revisions = null);

public sealed record SubtitleVideoMatch(
    [property: JsonPropertyName("strength")] string Strength,
    [property: JsonPropertyName("score")] int Score);

public sealed record SubtitleFontReport(
    [property: JsonPropertyName("releaseId")] string ReleaseId,
    [property: JsonPropertyName("applicable")] bool Applicable,
    [property: JsonPropertyName("complete")] bool Complete,
    [property: JsonPropertyName("requirements")] IReadOnlyList<SubtitleFontRequirement> Requirements,
    [property: JsonPropertyName("checksumSha256")] string? ChecksumSha256 = null,
    [property: JsonPropertyName("checksumVerified")] bool ChecksumVerified = false,
    [property: JsonPropertyName("format")] string? Format = null);

public sealed record SubtitleFontRequirement(
    [property: JsonPropertyName("family")] string Family,
    [property: JsonPropertyName("weight")] int Weight,
    [property: JsonPropertyName("italic")] bool Italic,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("suggestedFont")] SubtitleFontSuggestion? SuggestedFont,
    [property: JsonPropertyName("automaticDownload")] bool AutomaticDownload = false);

public sealed record SubtitleFontSuggestion(
    [property: JsonPropertyName("fileName")] string FileName,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("requiresConfirmation")] bool RequiresConfirmation,
    [property: JsonPropertyName("sha256")] string? Sha256 = null);

/// <summary>Wynik wyszukania napisów.</summary>
public sealed record SubtitleSearchResult(
    [property: JsonPropertyName("anime")] SubtitleAnime Anime,
    [property: JsonPropertyName("releases")] IReadOnlyList<SubtitleRelease> Releases,
    [property: JsonPropertyName("alternatives")] IReadOnlyList<SubtitleRelease>? Alternatives = null);

/// <summary>Stan bieżącej wersji wydania zwracany przez zapytanie zbiorcze.</summary>
public sealed record SubtitleRevisionItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("checksumSha256")] string? ChecksumSha256,
    [property: JsonPropertyName("sizeBytes")] long? SizeBytes,
    [property: JsonPropertyName("publishedAt")] DateTimeOffset? PublishedAt,
    [property: JsonPropertyName("version")] string? Version)
{
    public bool IsAvailable => string.Equals(Status, "available", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Odpowiedź zbiorczego sprawdzania wersji wydań.</summary>
public sealed record SubtitleRevisionBatch(
    [property: JsonPropertyName("items")] IReadOnlyList<SubtitleRevisionItem> Items);

internal sealed record SubtitleRevisionBatchRequest(
    [property: JsonPropertyName("releaseIds")] IReadOnlyList<string> ReleaseIds);

/// <summary>Parametry wyszukania napisów.</summary>
public sealed record SubtitleQuery(
    string AniListId,
    double? Season,
    double? Episode,
    IReadOnlyList<string> Languages,
    IReadOnlyList<string> Groups,
    bool VerifiedOnly,
    double MinimumRating,
    int Limit,
    string? SourceFamily = null,
    string? Karaoke = null,
    string? VideoFilename = null);

/// <summary>Błąd klienta AzureIllusion.</summary>
public sealed class AzureIllusionApiException : Exception
{
    /// <summary>Inicjalizuje błąd.</summary>
    public AzureIllusionApiException(string message, string? code = null, Exception? innerException = null, int? statusCode = null)
        : base(message, innerException)
    {
        Code = code;
        StatusCode = statusCode;
    }

    /// <summary>Kod błędu API.</summary>
    public string? Code { get; }

    public int? StatusCode { get; }

    public bool IsEndpointUnavailable => StatusCode is 404 or 405 or 501;
}
