// Run only against the isolated Windows Jellyfin pilot on loopback.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { mkdir, readFile, readdir, unlink, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';

const pilot = resolve(process.argv[2] ?? '');
const password = process.env.AZUREILLUSION_PILOT_PASSWORD;
assert.ok(pilot.endsWith('.local-server-pilot') && password, 'Provide the disposable pilot directory and pilot password');
const config = await readFile(join(pilot, 'config', 'network.xml'), 'utf8');
assert.match(config, /<InternalHttpPort>28096<\/InternalHttpPort>/);
assert.match(config, /<LocalNetworkAddresses>\s*<string>127\.0\.0\.1<\/string>\s*<\/LocalNetworkAddresses>/);
const origin = 'http://127.0.0.1:28096';
const fixture = join(pilot, 'synthetic-media');
const mkvFont = process.env.AZUREILLUSION_PILOT_MKV_FONT;
const covered = process.env.AZUREILLUSION_PILOT_MKV_COVERED === '1';
const title = 'AzureIllusion Sync Smoke Clip' + (mkvFont ? (covered ? ' Covered' : ' Partial') : '');
const reference = join(pilot, 'reference.pl.srt');
const external = join(fixture, title + '.pol.srt');
const assPath = join(fixture, title + '.pol.ass');
const video = join(fixture, title + (mkvFont ? '.mkv' : '.mp4'));
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const stamp = ms => new Date(ms).toISOString().slice(11, 23).replace('.', ',');
const dialogue = ['Ania zamyka drzwi do biblioteki', 'Marek idzie dziś szukać odpowiedzi',
    'Spójrz na światło w oknach ratusza', 'Jutro rano zobaczymy panoramę gór',
    'Na mapie zaznaczono wszystkie ścieżki', 'Stary tramwaj zatrzymał się na placu',
    'Herbata z cytryną już wystygła', 'Jedziemy za miasto drogą przez las',
    'Uważaj na rowerzystów przed mostem', 'Wszyscy wrócili spokojnie do domu',
    'Nowy rozdział zaczyna się w czwartek', 'Pociąg wreszcie dotarł do stacji'];
const srt = offset => dialogue.map((line, i) => {
    const time = 3000 + 6000 * i + offset;
    return `${i + 1}\n${stamp(time)} --> ${stamp(time + 1600)}\n${line}\n\n`;
}).join('');
await mkdir(fixture, {recursive:true});
await writeFile(reference, srt(850));
await writeFile(external, srt(0));
const expectedBytes = await readFile(external);
const libraryRoot = process.argv[4], fontPath = process.argv[5];
const assReleaseId = 'synthetic-font-pilot';
const ass = Buffer.from(`[Script Info]
ScriptType: v4.00+
PlayResX: 320
PlayResY: 180
[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: Default,Geist,25,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,1,0,2,10,10,10,1
[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
Dialogue: 0,0:00:00.50,0:01:10.00,Default,,0,0,0,,Weryfikacja czcionki Geist
`);
if (fontPath) await writeFile(assPath, ass);
const state = join(pilot, 'data', 'plugins', 'configurations', 'AzureIllusion');
await mkdir(state, {recursive:true});
function record(localPath, releaseId, bytes, format) {
    return {mediaKey:video.replaceAll('\\', '/').toLowerCase(), mediaPath:video, localPath, releaseId,
        checksum:hash(bytes), downloadedAtUtc:new Date(), language:'pl', format};
}
const stateFile = join(state, 'downloads.json');
const prior = await readFile(stateFile, 'utf8').then(JSON.parse, error => { if (error.code === 'ENOENT') return {downloads:[]}; throw error; });
const initial = record(external, 'synthetic-local-pilot', expectedBytes, 'srt');
const downloads = [...prior.downloads.filter(item => item.mediaKey !== initial.mediaKey), initial];
if (fontPath) downloads.push(record(assPath, assReleaseId, ass, 'ass'));
await writeFile(stateFile, JSON.stringify({schemaVersion:1, downloads}));
execFileSync('ffmpeg', ['-y', '-hide_banner', '-loglevel', 'error', '-f', 'lavfi', '-i', 'color=black:s=320x180:r=15:d=74',
    '-f', 'lavfi', '-i', 'anullsrc=channel_layout=stereo:sample_rate=44100', '-i', reference, '-map', '0:v:0', '-map', '1:a:0',
    '-map', '2:s:0', '-c:v', 'libx264', '-pix_fmt', 'yuv420p', '-c:a', 'aac', '-c:s', mkvFont ? 'srt' : 'mov_text', '-metadata:s:s:0',
    'language=pol', '-disposition:s:0', '0', '-avoid_negative_ts', 'disabled', '-t', '74',
    ...(mkvFont ? ['-attach',mkvFont,'-metadata:s:t:0','mimetype=application/x-truetype-font'] : []), video], {stdio:'inherit'});
if (process.env.AZUREILLUSION_PILOT_SEED_ONLY === '1') process.exit(0);

let token;
const auth = 'MediaBrowser Client="AzureIllusion pilot", Device="Local smoke", DeviceId="local-smoke-077", Version="0.7.7"';
async function request(path, {method = 'GET', body, binary = false} = {}) {
    const response = await fetch(origin + path, {method,
        headers: {Authorization:token ? `MediaBrowser Token="${token}"` : auth,
            ...(body === undefined ? {} : {'Content-Type':'application/json'})},
        body: body === undefined ? undefined : JSON.stringify(body), signal: AbortSignal.timeout(15000)});
    if (response.ok && binary) return {bytes:Buffer.from(await response.arrayBuffer()), headers:response.headers};
    const content = await response.text();
    assert.ok(response.ok, `${method} ${path}: ${response.status} ${content.slice(0, 350)}`);
    return content ? JSON.parse(content) : null;
}
const post = (path, body) => request(path, {method:'POST', body});
const info = await request('/System/Info/Public');
assert.equal(info.Version, '12.1.0');
const name = 'AzureIllusionPilot';
if (!info.StartupWizardCompleted) {
    await request('/Startup/User');
    await post('/Startup/User', {Name:name, Password:password});
    await post('/Startup/Complete');
}
const login = await post('/Users/AuthenticateByName', {Username:name, Pw:password});
token = login.AccessToken;
assert.ok(login.User.Policy.IsAdministrator && token);

const search = new URLSearchParams({searchTerm:title, recursive:'true', includeItemTypes:'Movie,Video', fields:'Path'});
const getItem = async () => (await request('/Items?' + search)).Items.find(item => item.Path?.toLowerCase() === video.toLowerCase());
let item = await getItem();
if (!item) {
    const library = 'AzureIllusion Synthetic Media';
    const existing = await request('/Library/VirtualFolders');
    if (!existing.some(row => row.Name === library)) {
        const options = new URLSearchParams({name:library, collectionType:'movies', paths:fixture, refreshLibrary:'true'});
        await post('/Library/VirtualFolders?' + options, {LibraryOptions:{EnableInternetProviders:false, SaveLocalMetadata:false,
            EnableRemoteContent:false, MovieMetadataFetchers:[], MovieImageFetchers:[]}});
    } else await post('/Library/Refresh');
    for (let tries = 0; tries < 40 && !item; tries++) { await sleep(500); item = await getItem(); }
}
assert.ok(item, 'Jellyfin scanned the synthetic video');
const getPlayback = () => post(`/Items/${item.Id}/PlaybackInfo?UserId=${login.User.Id}`, {});
let playback = await getPlayback();
if (fontPath && !playback.MediaSources[0].MediaStreams.some(stream => stream.IsExternal && stream.Codec === 'ass')) {
    await post(`/Items/${item.Id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=None`);
    for (let tries = 0; tries < 24; tries++) {
        await sleep(500);
        playback = await getPlayback();
        if (playback.MediaSources[0].MediaStreams.some(stream => stream.IsExternal && stream.Codec === 'ass')) break;
    }
}
const source = playback.MediaSources[0];
if (mkvFont) assert.equal(source.MediaAttachments?.length, 1, 'Jellyfin indexed the MKV attachment');
const tracks = source.MediaStreams.filter(stream => stream.Type === 'Subtitle');
console.log('Track metadata:', tracks.map(({Index, Codec, Language, IsExternal, IsForced}) => ({Index, Codec, Language, IsExternal, IsForced})));
const local = tracks.find(stream => stream.IsExternal && stream.Path.toLowerCase() === external.toLowerCase());
const embedded = tracks.find(stream => !stream.IsExternal);
assert.ok(local && embedded);
assert.equal(local.Language, embedded.Language);
assert.equal(source.Id.replaceAll('-', '').toLowerCase(), item.Id.replaceAll('-', '').toLowerCase());
assert.equal(local.Path.toLowerCase(), external.toLowerCase());
const before = await readdir(fixture);
const endpoint = '/Plugins/PolskieNapisyAnime/live-subtitles';
const body = {mediaId:item.Id, mediaSourceId:source.Id, subtitleIndex:local.Index, mode:'timing', hasVideoFonts:false};
const result = await post(endpoint, body);
assert.deepEqual(result, {status:'CONSTANT_SHIFT', offsetMs:850});
assert.equal((await post(endpoint, {...body, subtitleIndex:embedded.Index})).status, 'unmanaged');
assert.equal((await post(endpoint, {...body, mode:'fonts'})).fonts.length, 0);
assert.deepEqual(await readFile(external), expectedBytes);
assert.deepEqual(await readdir(fixture), before);
await writeFile(external, Buffer.concat([expectedBytes, Buffer.from('\n')]));
try {
    assert.equal((await post(endpoint, body)).status, 'unmanaged-or-edited');
} finally {
    await writeFile(external, expectedBytes);
}
console.log('Jellyfin 12.1 live API: +850 ms, internal track/edited file rejected, no added or modified subtitle after analysis.');
if (process.argv[3] && !mkvFont) {
    const { smokePlayback } = await import('./smoke-playback.mjs');
    await smokePlayback(process.argv[3], origin, info, login, item, local);
    assert.deepEqual(await readFile(external), expectedBytes);
    assert.deepEqual(await readdir(fixture), before);
}
if (libraryRoot && fontPath) {
    const { makeFixture } = await import('./smoke-font-library.mjs');
    const fixtureApi = await makeFixture(libraryRoot, pilot, ass, fontPath, assReleaseId);
    const configuration = '/Plugins/PolskieNapisyAnime/configuration';
    const current = await request(configuration);
    let configured = false;
    try {
        await post(configuration, {revision:current.revision, changes:{ApiBaseUrl:fixtureApi.base, ApiKey:'local-font-pilot'}});
        configured = true;
        const track = tracks.find(stream => stream.IsExternal && stream.Codec === 'ass');
        assert.ok(track, 'Jellyfin scanned the ASS sidecar');
        const localList = await request('/Plugins/PolskieNapisyAnime/subtitle-fonts/local?mediaId=' + item.Id);
        const localRows = localList.tracks.map(row => ({index:row.index ?? row.Index, releaseId:row.releaseId ?? row.ReleaseId,
            copyFileName:row.copyFileName ?? row.CopyFileName}));
        assert.deepEqual(localRows.map(row => [row.index,row.releaseId]), [[track.Index,assReleaseId]]);
        assert.ok(localRows[0].copyFileName.startsWith(title + '.'));
        const fontBody = {...body, subtitleIndex:track.Index, mode:'fonts', hasVideoFonts:Boolean(mkvFont)};
        if (covered) {
            assert.deepEqual(await post(endpoint, fontBody), {status:'ok', fonts:[]});
            assert.deepEqual(fixtureApi.requests, ['report'], 'a matching embedded face never downloads the library copy');
            if (process.argv[3]) {
                const {smokePlayback} = await import('./smoke-playback.mjs');
                await smokePlayback(process.argv[3], origin, info, login, item, track, {fontCovered:true});
            }
            console.log('MKV covered test: embedded Geist satisfied the requirement without transferring the library font.');
        } else {
        fixtureApi.setVariant('mismatch');
        assert.deepEqual(await post(endpoint, fontBody), {status:'ok', fonts:[]});
        assert.deepEqual(fixtureApi.requests, ['report'], 'a mismatched subtitle checksum stops the ZIP download');
        const cacheFile = join(state, 'font-cache', fixtureApi.checksum + '.font');
        const cachedAtStart = await readFile(cacheFile).then(bytes => hash(bytes) === fixtureApi.checksum, () => false);
        if (!cachedAtStart) {
            fixtureApi.setVariant('wrong-zip');
            const wrongZip = await post(endpoint, fontBody);
            assert.deepEqual(wrongZip.fonts ?? [], []);
            assert.ok(['ok','not-available'].includes(wrongZip.status));
            assert.deepEqual(fixtureApi.requests, ['report', 'report', 'preview'], 'changed ZIP content is never delivered');
        }
        fixtureApi.setVariant('correct');
        const result = await post(endpoint, fontBody);
        assert.equal(result.status, 'ok');
        assert.equal(result.fonts.length, 1);
        assert.equal(result.fonts[0].mimeType ?? result.fonts[0].MimeType, 'font/ttf');
        assert.equal(hash(Buffer.from(result.fonts[0].bytes ?? result.fonts[0].Bytes, 'base64')), fixtureApi.checksum);
        assert.equal(hash(await readFile(cacheFile)), fixtureApi.checksum);
        const correctTransferCount = cachedAtStart ? 0 : 2; // The first cold transfer is deliberately invalid.
        assert.equal(fixtureApi.requests.filter(x => x === 'preview').length, correctTransferCount);
        const copyResult = await request('/Plugins/PolskieNapisyAnime/subtitle-fonts/copy', {
            method:'POST', body:{releaseId:fixtureApi.copyReleaseId, approvedFontHashes:[fixtureApi.checksum]}, binary:true
        });
        assert.equal(copyResult.headers.get('x-azureillusion-embedded-fonts'), '1');
        assert.ok(copyResult.bytes.toString('utf8').includes('[Fonts]'));
        assert.deepEqual(fixtureApi.requests.slice(-2), ['report-copy','subtitle-copy']);
        const localCopyStart = fixtureApi.requests.length;
        const localCopy = await request('/Plugins/PolskieNapisyAnime/subtitle-fonts/copy', {
            method:'POST', body:{releaseId:assReleaseId, approvedFontHashes:[fixtureApi.checksum],
                mediaId:item.Id, subtitleIndex:track.Index}, binary:true
        });
        assert.deepEqual(localCopy.bytes, copyResult.bytes);
        const deliveredName = decodeURIComponent(localCopy.headers.get('x-azureillusion-copy-filename'));
        assert.equal(deliveredName, localRows[0].copyFileName);
        assert.match(deliveredName, /\.AzureIllusion-fonts-[a-f0-9]{12}\.pol\.ass$/);
        assert.deepEqual(fixtureApi.requests.slice(localCopyStart), ['report'], 'local mode reads the checked local subtitle, not the public download');
        await assert.rejects(() => request('/Plugins/PolskieNapisyAnime/subtitle-fonts/copy', {
            method:'POST', body:{releaseId:fixtureApi.copyReleaseId, approvedFontHashes:[fixtureApi.checksum],
                mediaId:item.Id, subtitleIndex:track.Index}, binary:true
        }), /409/);
        await writeFile(assPath, Buffer.concat([ass, Buffer.from('\n')]));
        try {
            assert.deepEqual((await request('/Plugins/PolskieNapisyAnime/subtitle-fonts/local?mediaId=' + item.Id)).tracks, []);
            await assert.rejects(() => request('/Plugins/PolskieNapisyAnime/subtitle-fonts/copy', {
                method:'POST', body:{releaseId:assReleaseId, approvedFontHashes:[fixtureApi.checksum],
                    mediaId:item.Id, subtitleIndex:track.Index}, binary:true
            }), /409/);
            assert.deepEqual(fixtureApi.requests.slice(localCopyStart), ['report'], 'wrong or edited local files do not fetch from the site');
        } finally { await writeFile(assPath, ass); }
        if (process.argv[3]) {
            const { smokePlayback } = await import('./smoke-playback.mjs');
            await smokePlayback(process.argv[3], origin, info, login, item, track, {fontChecksum:fixtureApi.checksum});
            assert.equal(fixtureApi.requests.at(-1), 'report');
        }
        assert.equal(fixtureApi.requests.filter(x => x === 'preview').length, correctTransferCount, 'browser and second release reuse the cached font');
        const namedCopy = join(fixture, deliveredName);
        assert.ok(!before.includes(deliveredName));
        await writeFile(namedCopy, localCopy.bytes, {flag:'wx'});
        try {
            await post(`/Items/${item.Id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=None`);
            let discovered;
            for (let tries = 0; tries < 24 && !discovered; tries++) {
                await sleep(350);
                discovered = (await getPlayback()).MediaSources[0].MediaStreams.find(s => s.IsExternal
                    && s.Path?.toLowerCase() === namedCopy.toLowerCase());
            }
            assert.equal(discovered?.Language, 'pol', 'the named copy is recognized as a separate Polish subtitle by Jellyfin');
            console.log('Local ASS copy: original stayed untouched, no subtitle redownload; named copy re-scanned as a separate Polish track.');
        } finally { await unlink(namedCopy); }
        assert.deepEqual(await readFile(assPath), ass);
        assert.deepEqual(await readdir(fixture), before);
        console.log('ASS library fixture: only the cold verified transfer saved Geist; another release and Web playback reused its hash. Original media files unchanged.');
        }
    } finally {
        fixtureApi.close();
        if (configured) {
            const updated = await request(configuration);
            await post(configuration, {revision:updated.revision, changes:{ApiBaseUrl:current.configuration.ApiBaseUrl,
                ApiKey:current.configuration.ApiKey}});
        }
    }
}
