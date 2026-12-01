// Stand-in transport/data for the public WebSubs API; the ASS/name/matching code is real WebSubs code.
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { once } from 'node:events';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { basename, dirname, join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

export async function makeFixture(root, pilot, subtitle, fontPath, releaseId) {
    const source = file => import(pathToFileURL(resolve(root, 'src/lib', file)).href);
    const [{subtitleFontRequirements}, {readFontNames}, {matchSubtitleFontRequirement}, {subtitleFontBundleCandidates}] =
        await Promise.all(['subtitle-font-requirements.ts','font-name-metadata.ts','subtitle-font-matching.ts',
            'subtitle-font-panel-policy.ts'].map(source));
    const font = await readFile(fontPath);
    const sha = bytes => createHash('sha256').update(bytes).digest('hex');
    const checksum = sha(font);
    const analysis = subtitleFontRequirements(subtitle.toString('utf8'), 'ASS');
    assert.ok(analysis.applicable && analysis.complete);
    assert.deepEqual(analysis.requirements.map(({family, weight, italic}) => ({family,weight,italic})), [{family:'Geist',weight:400,italic:false}]);
    const candidate = {id:'local-geist', sha256:checksum, fileName:basename(fontPath), source:'LIBRARY', downloadUrl:'/unused', faces:readFontNames(font)};
    const requirements = analysis.requirements.map(r => matchSubtitleFontRequirement(r, [candidate]));
    assert.equal(subtitleFontBundleCandidates(requirements, true).length, 1);
    const archive = join(pilot, 'fixture-fonts.zip');
    execFileSync('tar.exe', ['-a', '-cf', archive, '-C', dirname(fontPath), basename(fontPath)]);
    const zip = await readFile(archive);
    const wrongDir = join(pilot, 'fixture-font-mismatch');
    await mkdir(wrongDir, {recursive:true});
    const changed = Buffer.from(font);
    changed[changed.length - 1] ^= 0x01;
    await writeFile(join(wrongDir, basename(fontPath)), changed);
    const wrongArchive = join(pilot, 'fixture-font-mismatch.zip');
    execFileSync('tar.exe', ['-a', '-cf', wrongArchive, '-C', wrongDir, basename(fontPath)]);
    const wrongZip = await readFile(wrongArchive);
    const report = {releaseId, format:'ASS', applicable:true, complete:true, checksumVerified:true, checksumSha256:sha(subtitle), requirements};
    const copyReleaseId = releaseId + '-separate-release';
    const requests = [];
    let variant = 'correct';
    const server = createServer((request, response) => {
        const path = '/api/public/v1/subtitles/' + releaseId + '/fonts';
        if (request.headers.authorization !== 'Bearer local-font-pilot') return response.writeHead(401).end();
        if (request.method !== 'GET') return response.writeHead(405).end();
        if (request.url === '/api/public/v1/subtitles/file?type=subtitle&id=' + copyReleaseId) {
            requests.push('subtitle-copy');
            return response.writeHead(200, {'Content-Type':'application/octet-stream'}).end(subtitle);
        }
        if (request.url === '/api/public/v1/subtitles/' + copyReleaseId + '/fonts') {
            requests.push('report-copy');
            return response.writeHead(200, {'Content-Type':'application/json'}).end(JSON.stringify({ok:true,data:{...report,releaseId:copyReleaseId}}));
        }
        if (request.url === path) {
            requests.push('report');
            const data = variant === 'mismatch' ? {...report, checksumSha256:'0'.repeat(64)} : report;
            return response.writeHead(200, {'Content-Type':'application/json'}).end(JSON.stringify({ok:true,data}));
        }
        if (request.url === path + '/download?preview=1') {
            requests.push('preview');
            const payload = variant === 'wrong-zip' ? wrongZip : zip;
            return response.writeHead(200, {'Content-Type':'application/zip','Content-Length':payload.length}).end(payload);
        }
        return response.writeHead(404).end();
    });
    server.listen(0, '127.0.0.1');
    await once(server, 'listening');
    return {base:'http://127.0.0.1:' + server.address().port, copyReleaseId, checksum, requests,
        setVariant:value => {variant = value;}, close:() => server.close()};
}
