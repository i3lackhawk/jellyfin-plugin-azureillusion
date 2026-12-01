# Polskie Napisy Anime 0.7.11.0

Pełne wydanie wtyczki serwerowej dla **Jellyfin Server 12.1.0**. Wtyczka jest dostępna w [stabilnym katalogu Jellyfin](https://raw.githubusercontent.com/i3lackhawk/jellyfin-plugin-azureillusion/catalog/manifest.json).

- Kopia ASS z osadzonymi, zatwierdzonymi czcionkami na podstawie lokalnej ścieżki filmu lub odcinka. Oryginał pozostaje bez zmian.
- Wspólny lokalny magazyn czcionek oraz filtry wydań, m.in. BD, WEB, TV, DVD i karaoke.
- Opcjonalnie: automatyczne przesunięcie napisów względem wbudowanej ścieżki oraz doładowanie brakujących czcionek w Jellyfin Web.

`AzureIllusion_0.7.11.0.zip` zawiera wtyczkę serwerową. Opcjonalne pliki `JellyfinWeb_12.1_AzureIllusion_0.7.10*` zawierają zgodny klient Web i jego źródła — od 0.7.10 nie wymagał zmian. Funkcje odtwarzania na żywo są domyślnie wyłączone i wymagają [osobnej konfiguracji klienta Web](https://github.com/i3lackhawk/jellyfin-plugin-azureillusion/blob/v0.7.11.0/web-live/README.md).

Standardowe aplikacje PC i Android nie dziedziczą dodatku odtwarzacza Web. Mogą korzystać z przygotowanych osobno napisów tylko w zakresie obsługiwanym przez ich odtwarzacz. Wtyczka nie modyfikuje multimediów ani istniejących napisów.
