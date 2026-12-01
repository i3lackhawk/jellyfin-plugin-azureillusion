// Optional real browser stage for smoke-server.mjs.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';

async function until(check, label, timeout = 14000) {
    const deadline = Date.now() + timeout;
    do {
        const value = await check();
        if (value) return value;
        await sleep(180);
    } while (Date.now() < deadline);
    throw new Error('Timed out: ' + label);
}

export async function smokePlayback(chrome, origin, info, login, item, local, {fontChecksum, fontCovered} = {}) {
    assert.equal(origin, 'http://127.0.0.1:28096');
    const profile = await mkdtemp(join(tmpdir(), 'azjellyfin-smoke-'));
    const browser = spawn(chrome, ['--headless', '--disable-gpu', '--disable-background-networking', '--no-first-run',
        '--no-default-browser-check', '--disable-extensions', '--autoplay-policy=no-user-gesture-required',
        '--remote-debugging-port=0', '--user-data-dir=' + profile, 'about:blank'], {windowsHide:true, stdio:'ignore'});
    const closed = once(browser, 'close');
    let cdp;
    try {
        const debuggingPort = await until(async () => (await readFile(join(profile, 'DevToolsActivePort'), 'utf8').catch(() => '')).split('\n')[0], 'Chrome port');
        const targets = await (await fetch('http://127.0.0.1:' + debuggingPort + '/json/list')).json();
        const target = targets.find(t => t.type === 'page');
        cdp = new WebSocket(target.webSocketDebuggerUrl);
        await new Promise((ok, fail) => { cdp.addEventListener('open', ok, {once:true}); cdp.addEventListener('error', fail, {once:true}); });
        const callbacks = new Map(), pendingUrls = new Set(), responses = [];
        let sequence = 0;
        cdp.addEventListener('message', ({data}) => {
            const event = JSON.parse(data);
            if (event.id && callbacks.has(event.id)) {
                const {ok, fail} = callbacks.get(event.id);
                callbacks.delete(event.id);
                if (event.error) fail(new Error(event.error.message)); else ok(event.result);
            }
            if (event.method === 'Network.responseReceived' && event.params.response.url.endsWith('/live-subtitles')) {
                pendingUrls.add(event.params.requestId);
                responses.push(event.params.response.status);
            }
        });
        function call(method, params = {}) {
            const id = ++sequence;
            return new Promise((ok, fail) => {
                const timer = setTimeout(() => { callbacks.delete(id); fail(Error('CDP timeout: ' + method)); }, 5000);
                callbacks.set(id, {ok:value => {clearTimeout(timer); ok(value);}, fail:error => {clearTimeout(timer); fail(error);}});
                cdp.send(JSON.stringify({id, method, params}));
            });
        }
        async function evaluate(expression) {
            const value = await call('Runtime.evaluate', {expression, returnByValue:true});
            if (value.exceptionDetails) throw new Error(value.exceptionDetails.text);
            return value.result.value;
        }
        await call('Page.enable');
        await call('Network.enable');
        const credentials = JSON.stringify({Servers:[{Id:info.Id, Name:info.ServerName, ManualAddress:origin,
            LocalAddress:origin, AccessToken:login.AccessToken, UserId:login.User.Id, LastConnectionMode:2}]});
        await call('Page.addScriptToEvaluateOnNewDocument', {source:`
            if (location.origin === ${JSON.stringify(origin)}) {
                localStorage.setItem('jellyfin_credentials', ${JSON.stringify(credentials)});
                localStorage.setItem(${JSON.stringify(fontChecksum || fontCovered ? 'azureillusion.liveFonts' : 'azureillusion.liveTiming')},'1');
                if (${Boolean(fontChecksum || fontCovered)}) {
                    window.__pilotFonts = [];
                    const create = URL.createObjectURL.bind(URL);
                    URL.createObjectURL = blob => {
                        const url = create(blob);
                        if (blob?.type === 'font/ttf') blob.arrayBuffer().then(bytes => crypto.subtle.digest('SHA-256', bytes))
                            .then(hash => window.__pilotFonts.push(Array.from(new Uint8Array(hash), value => value.toString(16).padStart(2,'0')).join('')));
                        return url;
                    };
                }
            }`});
        const details = origin + '/web/index.html#/details?id=' + item.Id + '&serverId=' + info.Id;
        await call('Page.navigate', {url:details});
        try {
            await until(() => evaluate(`[...document.querySelectorAll('select.selectSubtitles, select')].some(s => [...s.options].some(o => o.value === '${local.Index}' && /external|zewnętrz/i.test(o.text)))`), 'external subtitle picker');
        } catch (error) {
            const state = await evaluate(`({path:location.hash,title:document.title,selectors:[...document.querySelectorAll('select')].slice(0,8).map(s=>[s.className,[...s.options].map(o=>[o.value,o.text])])})`);
            throw new Error(error.message + ' ' + JSON.stringify(state));
        }
        await evaluate(`(() => {
            const s = [...document.querySelectorAll('select')].find(x => [...x.options].some(o => o.value === '${local.Index}' && /external|zewnętrz/i.test(o.text)));
            s.value = '${local.Index}'; s.dispatchEvent(new Event('change', {bubbles:true}));
            document.querySelector('.btnPlayOrResume, .btnPlay').click();
        })()`);
        await until(() => pendingUrls.size, 'real playback request to plugin');
        assert.ok(responses.includes(200), 'companion is authenticated on Jellyfin 12.1');
        if (fontChecksum || fontCovered) {
            if (fontChecksum) await until(() => evaluate(`window.__pilotFonts.includes('${fontChecksum}')`), 'actual Jellyfin player received the approved font bytes');
            await until(() => evaluate(`[...document.querySelectorAll('canvas')].some(c => c.width > 0 && c.height > 0 && c.getContext('2d')?.getImageData(0,0,c.width,c.height).data.some((v,i)=>i%4===3&&v>0))`), 'actual ASS renderer drew the cue');
            if (fontCovered) assert.deepEqual(await evaluate('window.__pilotFonts'), []);
            console.log(fontCovered ? 'Chrome Jellyfin playback: ASS rendered using the ordinary attachment flow, with no injected font.'
                : 'Chrome Jellyfin playback: checksum-approved Geist TTF received into memory; ASS overlay drew the cue.');
            return;
        }
        const cueStarts = () => evaluate(`[...document.querySelectorAll('video')].flatMap(v => [...v.textTracks].flatMap(t => t.cues?.length ? [t.cues[0].startTime] : []))`);
        try {
            await until(async () => (await cueStarts()).some(t => Math.abs(t - 3.85) < 0.025), 'shifted cue during playback');
        } catch (error) {
            throw new Error(error.message + ': ' + JSON.stringify(await cueStarts()));
        }
        console.log('Chrome Jellyfin playback: real plugin call authenticated, first cue shifted from 3.000 s to 3.850 s.');
    } finally {
        cdp?.close();
        browser.kill();
        await closed;
        await rm(profile, {recursive:true, force:true, maxRetries:4, retryDelay:300});
    }
}
