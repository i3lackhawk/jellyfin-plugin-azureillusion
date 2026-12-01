// Optional Jellyfin Web companion. The stock client remains unchanged.
const sessions = new WeakMap();
const truth = key => { try { return globalThis.localStorage?.getItem(key) === '1'; } catch { return false; } };
const maxOffset = 4000;

export function stopLiveSubtitleTrack(player) {
    sessions.get(player)?.dispose();
    sessions.delete(player);
}

export function beginLiveSubtitleTrack(player, apiSource, item, source, track, deps = {}) {
    stopLiveSubtitleTrack(player);
    const enabled = deps.enabled ?? truth, codec = String(track?.Codec ?? '').toLowerCase();
    if (!apiSource || !item?.Id || !source?.Id || !Number.isInteger(track?.Index) || track.Index < 0 ||
        !track.IsExternal || !['srt', 'subrip', 'ass', 'ssa'].includes(codec) || track.DeliveryMethod === 'Encode') return null;
    const timing = enabled('azureillusion.liveTiming');
    const hasVideoFonts = (source.MediaAttachments ?? []).some(item => /font|truetype|opentype/i.test(item.MimeType ?? ''));
    const fonts = enabled('azureillusion.liveFonts') && codec === 'ass';
    if (!timing && !fonts) return null;
    let api;
    try { api = typeof apiSource === 'function' ? apiSource() : apiSource; } catch { return null; }
    if (!api) return null;

    let active = true;
    const cancels = new Set(), urls = [];
    async function request(mode, limit) {
        const abort = new AbortController();
        cancels.add(abort);
        const timer = setTimeout(() => abort.abort(), limit);
        try {
            const token = api.accessToken();
            if (typeof token !== 'string' || !/^[A-Za-z0-9._~-]+$/.test(token)) return null;
            const response = await (deps.fetch ?? fetch)(api.getUrl('Plugins/PolskieNapisyAnime/live-subtitles'), {
                method: 'POST', headers: { 'Content-Type': 'application/json', Authorization: `MediaBrowser Token="${token}"` },
                signal: abort.signal,
                body: JSON.stringify({ mediaId: item.Id, mediaSourceId: source.Id, subtitleIndex: track.Index, mode, hasVideoFonts })
            });
            if (!response.ok || !active) return null;
            return await response.json();
        } catch { return null; }
        finally { clearTimeout(timer); cancels.delete(abort); }
    }

    const delay = timing ? request('timing', 6500) : Promise.resolve(null);
    const assets = fonts ? request('fonts', hasVideoFonts ? 2400 : 1800) : Promise.resolve(null);
    const revoke = deps.revokeObjectURL ?? (url => URL.revokeObjectURL(url));
    const session = {
        isActive: () => active,
        async ready(apply, currentOffset = () => 0) {
            const data = await delay;
            const offset = data?.offsetMs ?? data?.OffsetMs, status = data?.status ?? data?.Status;
            if (active && status === 'CONSTANT_SHIFT' && Number.isInteger(offset) && Math.abs(offset) <= maxOffset && currentOffset() === 0)
                apply(-offset / 1000); // Jellyfin Web subtracts the player offset from cue timestamps.
        },
        async takeFonts() {
            const data = await assets;
            if (!active) return [];
            if (urls.length) return [...urls];
            const create = deps.createObjectURL ?? (blob => URL.createObjectURL(blob));
            let total = 0;
            for (const font of (data?.fonts ?? data?.Fonts ?? []).slice(0, 4)) {
                const mime = font.mimeType ?? font.MimeType, encoded = font.bytes ?? font.Bytes;
                if (!['font/ttf', 'font/otf'].includes(mime) || typeof encoded !== 'string' || (total += encoded.length) > 2_800_000) continue;
                try {
                    const bytes = Uint8Array.from(atob(encoded), character => character.charCodeAt(0));
                    urls.push(create(new Blob([bytes], { type: mime })));
                } catch { /* Continue with the renderer's normal fonts. */ }
            }
            return [...urls];
        },
        dispose() {
            active = false;
            for (const abort of cancels) abort.abort();
            for (const url of urls.splice(0)) revoke(url);
        }
    };
    sessions.set(player, session);
    return session;
}
