# AzureIllusion 0.7.11 — Jellyfin Web pilot

The regular Jellyfin plugin ZIP is server-side. Installing it alone does not run code in the player.
This optional companion is a source patch, not a production client deployment.

1. Use a disposable checkout of Jellyfin Web matching the Jellyfin server. Check player hooks first:
   `node web-live/patch-jellyfin-web.mjs PATH_TO_JELLYFIN_WEB --check`
2. Apply only to that checkout with `--apply`, then build using that Jellyfin Web checkout's instructions. Do not copy source code onto a running production server.
3. Use a pilot administrator account and enable **Opcje odtwarzania na żywo** in the plugin panel in that browser. Both switches default to off.
4. Play a local base source (not an alternate edition), select a downloaded, unedited AzureIllusion SRT/ASS, then verify timing or fonts. For automatic timing the video must have exactly one unforced built-in text track of the same language with adequate matching dialogue. Audio and cross-language timing remain in manual preview.
5. To allow fonts, set the Jellyfin process variable `AZUREILLUSION_LIVE_FONT_SHA256` to a comma-separated list of SHA-256 values of specific fonts you have the right to deliver to the renderer. A technical font flag is not a licence. For local MKV, an identified attached TTF/OTF with matching family, weight and italic flag wins; the plugin only offers the remaining approved matches. It does not modify the container. More than eight candidate attachments, unsupported font formats or an inspection timeout preserve the stock attachment path.

Playback does not write a copy of the subtitle. Approved fonts can be kept in the plugin's private `font-cache` folder, reused by Web playback and the manual ASS-copy tool. It holds up to 256 MiB or 512 files by default and evicts the least recently used files. `AZUREILLUSION_FONT_CACHE_MIB` accepts 0 (memory-only) through 1024. The plugin still checks the current release report and approval before serving cached bytes. The browser only receives the fonts used by its session, and switching tracks revokes temporary URLs.

The ordinary subtitle remains the fallback on a failed or slow analysis. Automatic Web playback does not support Android, native TV clients, alternative media versions, PGS or burned-in subtitles. The separate ASS file prepared manually only helps clients that can read ASS font attachments.

In the admin panel, open **Czcionki ASS i kopia dla aplikacji Jellyfin**, paste the movie/episode link and choose a managed ASS track. Download the copy and put it beside the media only if desired. Neither this tool nor the live player adds a new subtitle to the media directory. Use the same Web companion as in 0.7.10; this panel update is server-side.

## Local verification

The pilot build used Jellyfin Web `v12.1` (`fae41f33eb7cd636a9ef68984adb82bb247a6e1b`), `npm ci`, and `npm run build:production`.
After building, run `node web-live/smoke-chromium.mjs WEB_CHECKOUT CHROME_EXE TEST_TTF` from the plugin checkout. Keep the Web checkout's installed dependencies for this test.
The Chromium smoke test checks the compiled bundles, uses a simulated response from the plugin API over loopback, and draws an ASS cue using the Jellyfin Web build's libass worker.

On the disposable Windows server running at `127.0.0.1:28096`, with FFmpeg on PATH, set `AZUREILLUSION_PILOT_PASSWORD` for the isolated account and run `node web-live/smoke-server.mjs PATH_TO_LOCAL_SERVER_PILOT CHROME_EXE`. This overwrites synthetic fixture files and the pilot's download registry, so never use it with a real library. The clip has an embedded Polish text track and an external SRT. The test verifies the real API, a 0.850-second shift in the actual player, and unchanged subtitle files. If the test server already read a different registry, restart it after the fixture has been generated.

For the optional browser font test, launch the isolated server with the SHA-256 of the test Geist Regular TTF in `AZUREILLUSION_LIVE_FONT_SHA256`. From the WebSubs checkout (with `tsx` installed), run `node --import tsx PATH_TO_PLUGIN/web-live/smoke-server.mjs PATH_TO_LOCAL_SERVER_PILOT CHROME_EXE WEB_SUBS_CHECKOUT GEIST_TTF`. This exercises the actual WebSubs ASS parser and font matcher against local fixture data, then the real Jellyfin API, ZIP verification and Chrome renderer. It tests denial on a mismatched subtitle or font checksum without contacting the live WebSubs library.

Set `AZUREILLUSION_PILOT_MKV_FONT` to a different static family to check the missing-font case. Set it to the same Geist TTF and add `AZUREILLUSION_PILOT_MKV_COVERED=1` to check that a covered style downloads nothing. For both, `AZUREILLUSION_PILOT_SEED_ONLY=1` prepares the isolated fixture and download records before restarting Jellyfin.
