import test from 'node:test';
import assert from 'node:assert/strict';
import {beginLiveSubtitleTrack, stopLiveSubtitleTrack} from './azureillusion-live.mjs';
const api = {getUrl: path => 'https://jellyfin.example/' + path, accessToken: () => 'test-only'};
const item = {Id:'item'}, source = {Id:'version'}, track = {IsExternal:true,Codec:'ass',Index:3};
const reply = data => ({ok:true,json:async()=>data});

test('positive delay is converted to the web player convention, without changing manual sync', async () => {
    const player = {}, seen = [];
    const live = beginLiveSubtitleTrack(player, api, item, source, track, {enabled:key=>key.endsWith('Timing'),fetch: async(url, options)=>{
        const body = JSON.parse(options.body);
        assert.deepEqual(body, {mediaId:'item',mediaSourceId:'version',subtitleIndex:3,mode:'timing',hasVideoFonts:false});
        assert.ok(!url.includes(api.accessToken()));
        assert.equal(options.headers.Authorization, 'MediaBrowser Token="test-only"');
        assert.equal(options.headers['X-Emby-Token'], undefined);
        return reply({status:'CONSTANT_SHIFT',offsetMs:850});
    }});
    await live.ready(offset=>seen.push(offset));
    await live.ready(offset=>seen.push(offset),()=>0.5);
    assert.deepEqual(seen,[-0.85]);
    stopLiveSubtitleTrack(player);
});

test('changing track cancels pending requests and discards stale results', async () => {
    let finish, signal;
    const player = {};
    const old = beginLiveSubtitleTrack(player, api, item, source, track, {enabled:key=>key.endsWith('Timing'),fetch: (_url, options)=>{
        signal = options.signal;
        return new Promise(resolve=>{finish=resolve;});
    }});
    beginLiveSubtitleTrack(player, api, item, source, {...track,Index:4}, {enabled:()=>false});
    assert.equal(signal.aborted,true);
    finish(reply({status:'CONSTANT_SHIFT',offsetMs:850}));
    await old.ready(()=>assert.fail('stale result'));
});

test('approved font assets are memory-only and removed after track ends', async () => {
    const created=[], released=[];
    const player = {};
    const live = beginLiveSubtitleTrack(player, api, item, source, track, {enabled:key=>key.endsWith('Fonts'),
        fetch:async()=>reply({fonts:[{mimeType:'font/ttf',bytes:'YWJj'},{mimeType:'text/html',bytes:'YWJj'}]}),
        createObjectURL:blob=>{created.push(blob);return 'blob:test-font';},revokeObjectURL:url=>released.push(url)});
    assert.deepEqual(await live.takeFonts(),['blob:test-font']);
    assert.equal(await created[0].text(),'abc');
    stopLiveSubtitleTrack(player);
    assert.deepEqual(await live.takeFonts(),[]);
    assert.deepEqual(released,['blob:test-font']);
});

test('video font attachments are reported and failures do not block playback', async () => {
    const tracked = beginLiveSubtitleTrack({}, api, item, {...source,MediaAttachments:[{MimeType:'font/ttf'}]}, track,
        {enabled:key=>key.endsWith('Fonts'), fetch:(_url, init)=>{
            assert.equal(JSON.parse(init.body).hasVideoFonts, true);
            return reply({status:'attachments-preferred'});
        }});
    assert.deepEqual(await tracked.takeFonts(), []);
    const denied = beginLiveSubtitleTrack({}, api, item, source, track, {enabled:()=>true,fetch:async()=>({ok:false})});
    await denied.ready(()=>assert.fail('may not apply an unavailable offset'));
    assert.deepEqual(await denied.takeFonts(),[]);
});
