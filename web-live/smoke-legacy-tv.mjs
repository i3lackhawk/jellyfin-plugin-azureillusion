// Use only the disposable loopback Jellyfin server and its synthetic library.
import assert from 'node:assert/strict';
import {execFileSync} from 'node:child_process';
import {mkdir, readFile, writeFile} from 'node:fs/promises';
import {join, resolve} from 'node:path';
import {setTimeout as sleep} from 'node:timers/promises';

const pilot = resolve(process.argv[2] ?? '');
const password = process.env.AZUREILLUSION_PILOT_PASSWORD;
assert.ok(pilot.endsWith('.local-server-pilot') && password);
const configuration = await readFile(join(pilot, 'config', 'network.xml'), 'utf8');
assert.match(configuration, /<InternalHttpPort>28096<\/InternalHttpPort>/);
assert.match(configuration, /<LocalNetworkAddresses>\s*<string>127\.0\.0\.1<\/string>\s*<\/LocalNetworkAddresses>/);
const directory = join(pilot, 'synthetic-media');
await mkdir(directory, {recursive:true});
const baseline = 'AzureIllusion TV AVC AAC', difficult = 'AzureIllusion TV HEVC AC3';
const baselineVideo = join(directory, baseline + '.mp4'), difficultVideo = join(directory, difficult + '.mkv');
const encode = (path, args) => execFileSync('ffmpeg', ['-hide_banner','-nostdin','-loglevel','error','-y',
    '-f','lavfi','-i','testsrc2=s=640x360:r=24:d=9','-f','lavfi','-i','sine=frequency=440:sample_rate=48000:duration=9',
    '-c:v', ...args, '-ac','2','-shortest',path], {stdio:'inherit'});
encode(baselineVideo, ['libx264','-preset','ultrafast','-profile:v','baseline','-level:v','3.0','-pix_fmt','yuv420p','-c:a','aac']);
encode(difficultVideo, ['libx265','-preset','ultrafast','-pix_fmt','yuv420p10le','-x265-params','log-level=error:pools=2:frame-threads=2','-c:a','ac3']);
await writeFile(join(directory, baseline + '.pol.srt'), '1\n00:00:01,000 --> 00:00:07,000\nTest napisów zgodności TV.\n');

const origin = 'http://127.0.0.1:28096';
const client = 'MediaBrowser Client="AzureIllusion TV test", Device="Synthetic TV", DeviceId="local-legacy-tv", Version="1"';
let token = null;
async function request(path, {body, binary = false, method = body === undefined ? 'GET' : 'POST'} = {}) {
    const url = new URL(path, origin);
    assert.equal(url.origin, origin);
    const response = await fetch(url, {method, redirect:'error', signal:AbortSignal.timeout(22000),
        headers:{Authorization:token ? `${client}, Token="${token}"` : client, ...(body ? {'Content-Type':'application/json'} : {})},
        body:body ? JSON.stringify(body) : undefined});
    assert.ok(response.ok, `${method} ${url.pathname}: HTTP ${response.status}`);
    return binary ? Buffer.from(await response.arrayBuffer()) : response.status === 204 ? '' : response.text();
}
const json = async (path, body) => JSON.parse(await request(path, {body}));
const login = await json('/Users/AuthenticateByName', {Username:'AzureIllusionPilot', Pw:password});
token = login.AccessToken;
assert.ok(token && login.User.Policy.IsAdministrator);
const library = JSON.parse(await request('/Library/VirtualFolders'));
if (!library.some(f => f.Locations?.some(location => location.toLowerCase() === directory.toLowerCase()))) {
    const query = new URLSearchParams({name:'AzureIllusion Synthetic Media', collectionType:'movies', paths:directory, refreshLibrary:'true'});
    await request('/Library/VirtualFolders?' + query, {body:{LibraryOptions:{EnableInternetProviders:false, SaveLocalMetadata:false,
        MovieMetadataFetchers:[], MovieImageFetchers:[]}}});
} else await request('/Library/Refresh', {method:'POST'});
const titleQuery = new URLSearchParams({searchTerm:'AzureIllusion TV', recursive:'true', includeItemTypes:'Movie,Video', fields:'Path'});
let files = [];
for (let attempts = 0; attempts < 32; attempts++) {
    files = (await json('/Items?' + titleQuery)).Items;
    if ([baselineVideo, difficultVideo].every(path => files.some(f => f.Path?.toLowerCase() === path.toLowerCase()))) break;
    await sleep(500);
}
const getItem = filePath => files.find(f => f.Path?.toLowerCase() === filePath.toLowerCase());
// This intentionally conservative profile is not a claim about a specific Fire TV Stick generation.
const profile = {
    Name:'Synthetic legacy TV AVC/AAC',
    MaxStreamingBitrate:6000000,
    DirectPlayProfiles:[{Container:'mp4',Type:'Video',VideoCodec:'h264',AudioCodec:'aac'}],
    TranscodingProfiles:[{Container:'ts',Type:'Video',VideoCodec:'h264',AudioCodec:'aac',Protocol:'hls',
        Context:'Streaming',MaxAudioChannels:'2',MinSegments:1,SegmentLength:3}],
    SubtitleProfiles:[{Format:'srt',Method:'External'}]
};
const info = async path => {
    const item = getItem(path);
    assert.ok(item, 'Jellyfin indexed the fixture');
    const response = await json(`/Items/${item.Id}/PlaybackInfo?UserId=${login.User.Id}`, {
        DeviceProfile:profile,SubtitleStreamIndex:-1,MaxStreamingBitrate:6000000
    });
    assert.ok(response.MediaSources?.length, 'PlaybackInfo provided a source');
    return response.MediaSources[0];
};
const direct = await info(baselineVideo);
assert.equal(direct.SupportsDirectPlay, true);
assert.ok(!direct.TranscodingUrl);
const converted = await info(difficultVideo);
assert.equal(converted.SupportsDirectPlay, false);
assert.match(converted.TranscodingUrl, /\.m3u8(?:\?|$)/i);
const playlistLinks = body => body.split(/\r?\n/).map(s => s.trim()).filter(s => s && !s.startsWith('#'));
let playlistUrl = new URL(converted.TranscodingUrl, origin);
let playlist = await request(playlistUrl);
if (playlist.includes('#EXT-X-STREAM-INF')) {
    playlistUrl = new URL(playlistLinks(playlist)[0], playlistUrl);
    playlist = await request(playlistUrl);
}
assert.match(playlist, /#EXTINF/);
const payload = await request(new URL(playlistLinks(playlist)[0], playlistUrl), {binary:true});
const probe = JSON.parse(execFileSync('ffprobe', ['-v','error','-show_entries','stream=codec_name,codec_type','-of','json','-i','pipe:0'], {input:payload}));
assert.deepEqual(probe.streams.map(s => s.codec_name).sort(), ['aac','h264']);
console.log('Legacy TV simulation: AVC/AAC served via Direct Play; HEVC 10-bit + AC3 transcoded to verified HLS H.264 + AAC.');
