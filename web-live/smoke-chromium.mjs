// Usage: node smoke-chromium.mjs WEB_CHECKOUT CHROME_EXE TEST_TTF
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { mkdtemp, readFile, readdir, rm } from 'node:fs/promises';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import assert from 'node:assert/strict';

const [web, chrome, font] = process.argv.slice(2);
assert.ok(web && chrome && font, 'Provide the Jellyfin Web checkout, Chrome executable and a test TTF');
const dist = resolve(web, 'dist');
const files = await readdir(dist);
for (const part of ['htmlVideoPlayer-azureillusion-live-mjs.', 'htmlVideoPlayer-plugin.']) {
    const name = files.find(file => file.startsWith(part) && file.endsWith('.js'));
    assert.ok(name && (await readFile(join(dist, name), 'utf8')).includes('azureillusion.liveTiming'));
}
const fontBytes = await readFile(font);
const helper = await readFile(join(dirname(fileURLToPath(import.meta.url)), 'azureillusion-live.mjs'));
const octopus = await readFile(resolve(web, 'node_modules/@jellyfin/libass-wasm/dist/js/subtitles-octopus.js'));
const profile = await mkdtemp(join(tmpdir(), 'azureillusion-chrome-'));
const requests = [];
const result = Promise.withResolvers();
const html = `<!doctype html><meta charset="utf-8"><body data-result="pending">
<canvas width="640" height="360"></canvas>
<script src="/octopus.js"></script><script type="module">
import { beginLiveSubtitleTrack, stopLiveSubtitleTrack } from '/live.mjs';
try {
    const player = {};
    const api = {getUrl: path => '/' + path, accessToken: () => 'local-smoke-test'};
    const item = {Id:'item'}, source = {Id:'item'}, track = {IsExternal:true, Codec:'ass', Index:3};
    if (beginLiveSubtitleTrack(player, api, item, source, track) !== null) throw Error('Not off by default');
    localStorage.setItem('azureillusion.liveTiming', '1');
    localStorage.setItem('azureillusion.liveFonts', '1');
    const live = beginLiveSubtitleTrack(player, api, item, source, track);
    let offset, manual = 1;
    await live.ready(value => { offset = value; }, () => manual);
    if (offset !== undefined) throw Error('Manual override lost');
    manual = 0;
    await live.ready(value => { offset = value; }, () => manual);
    if (offset !== -0.85) throw Error('Wrong offset: ' + offset);
    const fonts = await live.takeFonts();
    if (fonts.length !== 1 || !fonts[0].startsWith('blob:')) throw Error('Expected temporary font URL');
    const bytes = await (await fetch(fonts[0])).arrayBuffer();
    if (bytes.byteLength !== ${fontBytes.length}) throw Error('Wrong font bytes');
    const spec = '[Script Info]\\nScriptType: v4.00+\\nPlayResX: 640\\nPlayResY: 360\\n[V4+ Styles]\\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\\nStyle: Default,Geist,40,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,1,0,2,10,10,10,1\\n[Events]\\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\\nDialogue: 0,0:00:00.00,0:00:10.00,Default,,0,0,0,,Smoke test\\n';
    const canvas = document.querySelector('canvas');
    const renderer = await new Promise((ok, fail) => {
        const instance = new SubtitlesOctopus({
            canvas, subContent: spec, fonts,
            workerUrl: '/libraries/subtitles-octopus-worker.js',
            legacyWorkerUrl: '/libraries/subtitles-octopus-worker-legacy.js',
            onReady: () => ok(instance), onError: reason => fail(Error(String(reason)))
        });
    });
    renderer.setCurrentTime(1);
    const ctx = canvas.getContext('2d');
    let rendered = false;
    for (let attempt = 0; attempt < 30 && !rendered; attempt++) {
        await new Promise(done => setTimeout(done, 100));
        rendered = ctx.getImageData(0, 0, canvas.width, canvas.height).data.some((value, i) => i % 4 === 3 && value > 0);
    }
    if (!rendered) throw Error('ASS renderer did not draw the subtitle');
    renderer.dispose();
    stopLiveSubtitleTrack(player);
    try { await fetch(fonts[0]); throw Error('Font URL still active'); }
    catch (error) { if (!(error instanceof TypeError)) throw error; }
    document.body.dataset.result = 'ok';
} catch (error) { document.body.dataset.result = String(error); }
await fetch('/result', {method:'POST', body:document.body.dataset.result});
</script>`;
const server = createServer(async (req, res) => {
    try {
        if (req.url === '/result' && req.method === 'POST') {
            let raw = '';
            for await (const chunk of req) raw += chunk;
            result.resolve(raw);
            return res.end();
        }
        if (req.url === '/Plugins/PolskieNapisyAnime/live-subtitles' && req.method === 'POST') {
            let raw = '';
            for await (const chunk of req) raw += chunk;
            const body = JSON.parse(raw);
            assert.equal(req.headers.authorization, 'MediaBrowser Token="local-smoke-test"');
            assert.equal(req.headers['x-emby-token'], undefined);
            assert.equal(body.subtitleIndex, 3);
            requests.push(body.mode);
            res.setHeader('content-type', 'application/json');
            return res.end(JSON.stringify(body.mode === 'timing' ? {status:'CONSTANT_SHIFT', offsetMs:850}
                : {status:'ok', fonts:[{mimeType:'font/ttf', bytes:fontBytes.toString('base64')}]}));
        }
        if (req.url === '/') { res.setHeader('content-type', 'text/html'); return res.end(html); }
        if (req.url === '/live.mjs' || req.url === '/octopus.js') {
            res.setHeader('content-type', 'text/javascript');
            return res.end(req.url === '/live.mjs' ? helper : octopus);
        }
        if (/^\/libraries\/(?:subtitles-octopus-worker(?:-legacy)?\.(?:wasm|js)|default\.woff2)$/.test(req.url)) {
            res.setHeader('content-type', req.url.endsWith('.wasm') ? 'application/wasm' : 'text/javascript');
            return res.end(await readFile(join(dist, req.url.slice(1))));
        }
        res.writeHead(404).end();
    } catch { res.writeHead(500).end(); }
});
try {
    server.listen(0, '127.0.0.1');
    await once(server, 'listening');
    const browser = spawn(chrome, ['--headless', '--disable-gpu', '--disable-background-networking', '--no-first-run',
        '--disable-extensions', '--no-default-browser-check', '--user-data-dir=' + profile,
        'http://127.0.0.1:' + server.address().port], {windowsHide:true});
    let errors = '';
    browser.stdout.resume();
    browser.stderr.setEncoding('utf8').on('data', data => { errors += data; });
    const closed = once(browser, 'close');
    const deadline = setTimeout(() => result.resolve('Chrome timed out'), 15000);
    try {
        const status = await Promise.race([result.promise, closed.then(([code]) => 'Chrome exited (' + code + ')')]);
        assert.equal(status, 'ok', status + '\n' + errors);
        assert.deepEqual(requests.sort(), ['fonts', 'timing']);
    } finally { clearTimeout(deadline); browser.kill(); await closed; }
    console.log('Chrome smoke passed: signed timing, manual override, temporary TTF and libass subtitle rendering.');
} finally {
    server.close();
    await rm(profile, {recursive:true, force:true, maxRetries:3, retryDelay:300});
}
