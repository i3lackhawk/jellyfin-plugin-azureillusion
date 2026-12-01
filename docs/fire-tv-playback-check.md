# Jellyfin na Fire TV Stick — diagnostyka odtwarzania

Test lokalny: uruchom odizolowanego Jellyfina na `127.0.0.1:28096` z kontem pilotowym i biblioteką syntetyczną. Ustaw `AZUREILLUSION_PILOT_PASSWORD` i z katalogu wtyczki wykonaj:

```text
node web-live/smoke-legacy-tv.mjs PATH_TO_LOCAL_SERVER_PILOT
```

Wymaga `ffmpeg` oraz `ffprobe` w PATH. Test tworzy tylko dwa syntetyczne filmy i plik SRT w izolowanej bibliotece. Sprawdza Direct Play H.264/AAC i faktyczne dostarczenie segmentu HLS z wideo H.264 oraz audio AAC po konwersji próbki HEVC 10-bit/AC3. Nie jest to profil konkretnego urządzenia ani potwierdzenie zgodności fizycznego Fire TV Sticka.

Na urządzeniu, dla jednego filmu, który nie działa:

1. Zapisz model Fire TV Sticka, wersję Fire OS i wersję aplikacji Jellyfin.
2. Włącz ten sam film kolejno bez napisów, z SRT oraz z ASS. Zachowaj tę samą jakość i wersję filmu; ustawienia przełączaj po jednej rzeczy.
3. W panelu serwera sprawdź tryb aktywnej sesji i przyczynę konwersji. Jeśli sesja nie powstaje lub konwersja przerywa, porównaj czas próby z logiem serwera i ewentualnym logiem FFmpeg.
4. Jeśli działa bez napisów, ale nie z ASS, zacznij od toru napisów. Jeśli nie ma tylko dźwięku, sprawdź wybraną ścieżkę audio i passthrough. Jeśli nie działa nawet bez napisów, przetestuj tymczasowo niższą jakość na tym urządzeniu i sprawdź, czy serwer faktycznie zaczął konwertować.

Nie zmieniaj globalnych ustawień sprzętowego transkodowania, nie przerabiaj oryginałów i nie wymuszaj konwersji wszystkim klientom przed ustaleniem powodu.
