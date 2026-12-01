import {readFile, writeFile, copyFile, access} from 'node:fs/promises';
import path from 'node:path';
import {fileURLToPath,pathToFileURL} from 'node:url';

const unique = (source, before, after) => {
    if (source.split(before).length !== 2) throw new Error('Unsupported or already patched Jellyfin Web source: ' + before.slice(0, 100));
    return source.replace(before, () => after);
};

export function patchWebPlayer(source) {
    source = "import { beginLiveSubtitleTrack, stopLiveSubtitleTrack } from './azureillusion-live.mjs';\n" + source;
    source = unique(source,"        this.#currentAssRenderer = null;\n\n        const pgsOrVobSubRenderer",
        "        this.#currentAssRenderer = null;\n        if (targetTrackIndex === undefined || !this.isSecondaryTrack(targetTrackIndex)) stopLiveSubtitleTrack(this);\n\n        const pgsOrVobSubRenderer");
    source = unique(source, "    renderSsaAss(videoElement, track, item) {", "    renderSsaAss(videoElement, track, item, live) {");
    source = unique(source, "    renderSubtitlesWithCustomElement(videoElement, track, item, targetTextTrackIndex) {",
        "    renderSubtitlesWithCustomElement(videoElement, track, item, targetTextTrackIndex, live) {");
    source = unique(source, "                this.#currentTrackEvents = subtitleData.TrackEvents;",
        "                this.#currentTrackEvents = subtitleData.TrackEvents;\n                void live?.ready(offset => this.setTrackEventsSubtitleOffset(subtitleData.TrackEvents, offset, targetTextTrackIndex), () => this.getSubtitleOffset());");
    source = unique(source, "            if (!this.#mediaElement) return;\n\n            const subtitleAppearance",
        "            if (!this.#mediaElement || (live && !live.isActive())) return;\n\n            const subtitleAppearance");
    source = unique(source, "    async renderTracksEvents(videoElement, track, item, targetTextTrackIndex = PRIMARY_TEXT_TRACK_INDEX) {",
        "    async renderTracksEvents(videoElement, track, item, targetTextTrackIndex = PRIMARY_TEXT_TRACK_INDEX) {\n"
        + "        const live = !this.isSecondaryTrack(targetTextTrackIndex) ? beginLiveSubtitleTrack(this, () => ServerConnections.getApiClient(item), item, this._currentPlayOptions.mediaSource, track) : null;");
    source = unique(source, "                this.renderSsaAss(videoElement, track, item);",
        "                this.renderSsaAss(videoElement, track, item, live);");
    source = unique(source, "                this.renderSubtitlesWithCustomElement(videoElement, track, item, targetTextTrackIndex);",
        "                this.renderSubtitlesWithCustomElement(videoElement, track, item, targetTextTrackIndex, live);");
    source = unique(source, "            if (!this.#mediaElement) return;\n\n            console.debug(`downloaded",
        "            if (!this.#mediaElement || (live && !live.isActive())) return;\n\n            console.debug(`downloaded");
    source = unique(source, "            trackElement.mode = 'showing';\n        });\n    }",
        "            trackElement.mode = 'showing';\n            void live?.ready(offset => this.setTextTrackSubtitleOffset(trackElement, offset, targetTextTrackIndex), () => this.getSubtitleOffset());\n        });\n    }");
    source = unique(source, "                resolveUrl(options.legacyWorkerUrl)\n            ]).then(([config, workerUrl, legacyWorkerUrl]) => {",
        "                resolveUrl(options.legacyWorkerUrl),\n                live?.takeFonts() ?? []\n            ]).then(([config, workerUrl, legacyWorkerUrl, sessionFonts]) => {\n"
        + "                if (live && !live.isActive()) return;\n"
        + "                availableFonts.push(...sessionFonts);\n"
        + "                const createRenderer = () => {\n"
        + "                    if (live && !live.isActive()) return;\n"
        + "                    this.#currentAssRenderer = new SubtitlesOctopus(options);\n"
        + "                    const renderer = this.#currentAssRenderer;\n"
        + "                    void live?.ready(offset => { if (this.#currentAssRenderer === renderer) this._setSubtitleOffset(offset); }, () => this.getSubtitleOffset());\n"
        + "                };");
    source = unique(source, "                        this.#currentAssRenderer = new SubtitlesOctopus(options);",
        "                        createRenderer();");
    source = unique(source, "                } else {\n                    this.#currentAssRenderer = new SubtitlesOctopus(options);",
        "                } else {\n                    createRenderer();");
    return source;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
    const root = process.argv[2];
    if (!root || !['--check', '--apply'].includes(process.argv[3])) throw new Error('Usage: node patch-jellyfin-web.mjs JELLYFIN_WEB_CHECKOUT --check|--apply');
    const player = path.resolve(root, 'src/plugins/htmlVideoPlayer/plugin.js');
    const patched = patchWebPlayer((await readFile(player, 'utf8')).replace(/\r\n/g, '\n'));
    if (process.argv[3] === '--apply') {
        const companion = path.join(path.dirname(player), 'azureillusion-live.mjs');
        if (await access(companion).then(() => true, () => false)) throw new Error('Companion already exists. Use a fresh checkout.');
        await copyFile(fileURLToPath(new URL('./azureillusion-live.mjs', import.meta.url)), companion);
        await writeFile(player, patched, 'utf8');
    }
    console.log(process.argv[3] === '--apply' ? 'Patched the local Jellyfin Web source. It still needs to be built.' : 'Compatible player hooks found. No writes.');
}
