using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.AzureIllusion.Configuration;

/// <summary>
/// Sposób wyboru grup tłumaczeniowych.
/// </summary>
public enum GroupSelectionMode
{
    /// <summary>Najlepiej ocenione wydania niezależnie od grupy.</summary>
    BestRated,

    /// <summary>Tylko grupy wskazane przez administratora.</summary>
    SelectedGroups,
}

public enum ReleaseSelectionMode
{
    All,
    BestOnly,
}

public enum ReleaseSourceMode
{
    Any,
    BluRay,
    Web,
    Tv,
    Dvd,
}

/// <summary>
/// Konfiguracja wtyczki AzureIllusion.
/// </summary>
public sealed class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Inicjalizuje domyślne ustawienia.</summary>
    public PluginConfiguration()
    {
        ApiBaseUrl = "https://subs.azureillusion.ovh";
        ApiKey = string.Empty;
        EnableAutomaticSearch = true;
        AllowJellyfinAutomaticSearch = false;
        EnableSubtitleUpdates = true;
        EnableDiagnosticLogging = false;
        GroupSelection = GroupSelectionMode.BestRated;
        SelectedGroupSlugs = [];
        IgnoredGroupSlugs = [];
        PriorityGroupSlugs = [];
        MinimumFreeSpaceMegabytes = 512;
        KeepPreviousSubtitleBackup = true;
        MaximumGroups = 0;
        MinimumRating = 0;
        VerifiedOnly = false;
        Languages = ["pl"];
        SelectedLibraryPaths = [];
        ReleaseSelection = ReleaseSelectionMode.All;
        EnableExactTitleFallback = true;
        RequestTimeoutSeconds = 30;
        UpdateBatchSize = 250;
        ExternalIdMappingsJson = "{}";
    }

    /// <summary>Adres strony AzureIllusion.</summary>
    public string ApiBaseUrl { get; set; }

    /// <summary>Klucz publicznego API.</summary>
    public string ApiKey { get; set; }

    /// <summary>Czy pozwalać zadaniom Jellyfin na automatyczne wyszukiwanie.</summary>
    public bool EnableAutomaticSearch { get; set; }

    /// <summary>
    /// Pozwala ogólnemu zadaniu Jellyfin wywoływać dostawcę automatycznie.
    /// Domyślnie wyłączone, ponieważ automatyzacją zarządza własne zadanie wtyczki.
    /// </summary>
    public bool AllowJellyfinAutomaticSearch { get; set; }

    /// <summary>Controls updates for subtitles previously downloaded by this plugin.</summary>
    public bool EnableSubtitleUpdates { get; set; }

    /// <summary>Włącza szczegółowe, bezpieczne logi diagnostyczne bez klucza API.</summary>
    public bool EnableDiagnosticLogging { get; set; }

    /// <summary>Controls group selection mode.</summary>
    public GroupSelectionMode GroupSelection { get; set; }

    /// <summary>Slugi wybranych grup.</summary>
    public string[] SelectedGroupSlugs { get; set; }

    /// <summary>Slugi grup, których wydania nigdy nie mają być pobierane.</summary>
    public string[] IgnoredGroupSlugs { get; set; }

    /// <summary>Slugi grup w kolejności preferowanej przez administratora.</summary>
    public string[] PriorityGroupSlugs { get; set; }

    /// <summary>Minimalna rezerwa wolnego miejsca przed pobraniem.</summary>
    public int MinimumFreeSpaceMegabytes { get; set; }

    /// <summary>Czy zachowywać jedną poprzednią wersję aktualizowanego pliku.</summary>
    public bool KeepPreviousSubtitleBackup { get; set; }

    /// <summary>Maksymalna liczba różnych grup. Zero oznacza wszystkie.</summary>
    public int MaximumGroups { get; set; }

    /// <summary>Minimalna ocena wydania w skali 0-10.</summary>
    public double MinimumRating { get; set; }

    /// <summary>Czy pokazywać wyłącznie zweryfikowane wydania.</summary>
    public bool VerifiedOnly { get; set; }

    /// <summary>Akceptowane warianty języka, np. pl i pl2.</summary>
    public string[] Languages { get; set; }

    public string[] SelectedLibraryPaths { get; set; }

    public ReleaseSelectionMode ReleaseSelection { get; set; }

    public ReleaseSourceMode ReleaseSource { get; set; }

    public bool ShowKaraokeOnlyInManualSearch { get; set; }

    public bool RequireVideoEditionMatchForAutomaticDownloads { get; set; }

    /// <summary>Czy przy braku AniList ID próbować jednoznacznego tytułu i roku.</summary>
    public bool EnableExactTitleFallback { get; set; }

    /// <summary>Limit czasu pojedynczego zapytania.</summary>
    public int RequestTimeoutSeconds { get; set; }

    /// <summary>Maksymalna liczba zarządzanych napisów w jednej porcji zapytania (cały przebieg obejmuje wszystkie).</summary>
    public int UpdateBatchSize { get; set; }

    /// <summary>
    /// Lokalne mapowanie identyfikatorów Jellyfin na AniList. Przykład:
    /// {"anidb:123":456,"kitsu:abc":456}. Dane nie są wysyłane do strony.
    /// </summary>
    public string ExternalIdMappingsJson { get; set; }
}
