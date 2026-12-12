import './setup';
import { describe, it, before, after } from 'node:test';
import * as assert from 'node:assert/strict';
import * as crypto from 'crypto';
import * as fs from 'fs';
import * as http from 'http';
import * as os from 'os';
import * as path from 'path';
import { execFileSync } from 'child_process';
import { AddressInfo } from 'net';
import {
    ReleaseManifest, currentPlatform, describeFile, fileUrl, findProgram, hasDesktopRuntime, installFolder, installedFolders,
    isAllowedUrl, manifestUrl, parseManifest, releaseBaseUrl, selectFile, versionsToRemove
} from '../launcher/appRelease';
import { downloadFile, fetchText, installRelease, installedProgram, removeOldVersions } from '../launcher/appInstall';
import { downloadedProgram } from '../launcher/appDownload';

const sha = (text: string) => crypto.createHash('sha256').update(text).digest('hex');

function manifest(files: Partial<ReleaseManifest['files'][number]>[]): ReleaseManifest {
    return {
        schema: 1, version: '0.9.1', tag: 'v0.9.1', commit: 'abc', repository: 'drealform/contrepoint',
        releaseUrl: 'https://github.com/drealform/contrepoint/releases/tag/v0.9.1',
        sourceUrl: 'https://github.com/drealform/contrepoint/tree/abc',
        files: files.map((f) => ({ name: 'x.zip', kind: 'app-wpf', platform: 'win-x64', requires: null, size: 10, sha256: sha('x'), url: 'https://example.com/x.zip', ...f }))
    };
}

describe('the release manifest and the build this machine needs', () => {
    it('reads the release address from the environment, for tests and drafts', () => {
        assert.equal(releaseBaseUrl({}), 'https://github.com/drealform/contrepoint/releases/download');
        assert.equal(releaseBaseUrl({ WB_RELEASE_BASE_URL: 'http://localhost:9/rel/' }), 'http://localhost:9/rel');
        assert.equal(manifestUrl('https://h/d', '1.2.3'), 'https://h/d/v1.2.3/contrepoint-manifest.json');
        // File links come from the release address, never from the manifest.
        assert.equal(fileUrl('https://h/d', '1.2.3', 'a b.zip'), 'https://h/d/v1.2.3/a%20b.zip');
    });

    it('downloads over HTTPS only, plain HTTP only from this machine', () => {
        assert.ok(isAllowedUrl('https://github.com/a'));
        assert.ok(isAllowedUrl('http://localhost:8080/a'));
        assert.ok(isAllowedUrl('http://127.0.0.1/a'));
        assert.ok(!isAllowedUrl('http://github.com/a'));
        assert.ok(!isAllowedUrl('file:///etc/passwd'));
    });

    it('accepts only a manifest for this version with sound file entries', () => {
        const good = manifest([{}]);
        assert.equal(parseManifest(JSON.stringify(good), '0.9.1').files.length, 1);
        assert.throws(() => parseManifest(JSON.stringify(good), '0.9.2'), /for 0\.9\.1, not 0\.9\.2/);
        assert.throws(() => parseManifest(JSON.stringify(manifest([{ name: '../evil.zip' }])), '0.9.1'), /bad file name/);
        assert.throws(() => parseManifest(JSON.stringify(manifest([{ sha256: 'ABC' }])), '0.9.1'), /bad SHA-256/);
        assert.throws(() => parseManifest(JSON.stringify(manifest([{ url: 'http://evil.example/x.zip' }])), '0.9.1'), /bad link/);
        assert.throws(() => parseManifest('{', '0.9.1'), /not valid JSON/);
        for (const repository of ['evil.example/x#', 'a/b/c', '../x', '', undefined]) {
            assert.throws(() => parseManifest(JSON.stringify({ ...good, repository }), '0.9.1'), /owner\/name repository/, String(repository));
        }
    });

    it('names the platforms the release builds for', () => {
        assert.equal(currentPlatform('win32', 'x64'), 'win-x64');
        assert.equal(currentPlatform('linux', 'x64'), 'linux-x64');
        assert.equal(currentPlatform('darwin', 'arm64'), 'macos');
        assert.equal(currentPlatform('win32', 'arm64'), null);
    });

    it('picks the small WPF build only when a .NET Desktop Runtime 10 or later is installed', () => {
        const release = manifest([
            { name: 'small.zip', kind: 'app-wpf-small' }, { name: 'full.zip', kind: 'app-wpf' },
            { name: 'g-win.zip', kind: 'app-godot' }, { name: 'g-linux.tar.gz', kind: 'app-godot', platform: 'linux-x64' }
        ]);
        assert.equal(selectFile(release, 'wpf', 'win-x64', true)?.name, 'small.zip');
        assert.equal(selectFile(release, 'wpf', 'win-x64', false)?.name, 'full.zip');
        assert.equal(selectFile(release, 'godot', 'win-x64', true)?.name, 'g-win.zip');
        assert.equal(selectFile(release, 'godot', 'linux-x64', false)?.name, 'g-linux.tar.gz');
        assert.equal(selectFile(release, 'wpf', 'linux-x64', true), null);
        assert.match(describeFile(release.files[0]), /needs the \.NET Desktop Runtime 10 or later/);
    });

    it('finds the desktop runtime by its folders, 10 or later', () => {
        const dirs: Record<string, string[]> = {
            [path.join('C:\\PF', 'dotnet', 'shared', 'Microsoft.WindowsDesktop.App')]: ['6.0.36', '8.0.11', '10.0.1']
        };
        const list = (dir: string) => dirs[dir] ?? [];
        assert.ok(hasDesktopRuntime({ ProgramFiles: 'C:\\PF' }, list));
        // The small build targets .NET 10: a runtime 8 cannot run it.
        dirs[path.join('C:\\PF', 'dotnet', 'shared', 'Microsoft.WindowsDesktop.App')] = ['6.0.36', '8.0.11'];
        assert.ok(!hasDesktopRuntime({ ProgramFiles: 'C:\\PF' }, list));
        dirs[path.join('C:\\PF', 'dotnet', 'shared', 'Microsoft.WindowsDesktop.App')] = ['11.0.0'];
        assert.ok(hasDesktopRuntime({ ProgramFiles: 'C:\\PF' }, list));
        // A missing or unreadable folder means no runtime there, not an error.
        assert.ok(!hasDesktopRuntime({ ProgramFiles: path.join(os.tmpdir(), 'no-such-folder-contrepoint') }));
    });

    it('keeps the current version, the one before it and every newer one', () => {
        assert.deepEqual(versionsToRemove(['0.9.0', '0.9.1', '0.8.5', '0.10.0'], '0.9.1'), ['0.8.5']);
        assert.deepEqual(versionsToRemove(['0.9.1'], '0.9.1'), []);
        // A rollback to 0.9.0 keeps 0.9.1 and 0.10.0 for the next upgrade.
        assert.deepEqual(versionsToRemove(['0.8.0', '0.8.5', '0.9.0', '0.9.1', '0.10.0'], '0.9.0'), ['0.8.0']);
    });

    it('lists the small WPF build only while the desktop runtime is installed, best first', () => {
        assert.deepEqual(installedFolders('wpf', 'win-x64', true), ['app-wpf-small-win-x64', 'app-wpf-win-x64']);
        assert.deepEqual(installedFolders('wpf', 'win-x64', false), ['app-wpf-win-x64']);
        assert.deepEqual(installedFolders('godot', 'linux-x64', false), ['app-godot-linux-x64']);
        assert.deepEqual(installedFolders('wpf', 'linux-x64', true), []);
    });

    it('does not reuse a downloaded small WPF build once the desktop runtime is gone', () => {
        const storage = fs.mkdtempSync(path.join(os.tmpdir(), 'contrepoint-cached-'));
        try {
            const context = { globalStorageUri: { fsPath: storage }, extension: { packageJSON: { version: '0.9.1' } } } as any;
            const small = path.join(storage, 'app', '0.9.1', 'app-wpf-small-win-x64');
            fs.mkdirSync(small, { recursive: true });
            fs.writeFileSync(path.join(small, 'Contrepoint.Wpf.exe'), 'program');
            assert.equal(downloadedProgram(context, 'wpf', 'win-x64', () => true), path.join(small, 'Contrepoint.Wpf.exe'));
            assert.equal(downloadedProgram(context, 'wpf', 'win-x64', () => false), null);

            const full = path.join(storage, 'app', '0.9.1', 'app-wpf-win-x64');
            fs.mkdirSync(full, { recursive: true });
            fs.writeFileSync(path.join(full, 'Contrepoint.Wpf.exe'), 'program');
            assert.equal(downloadedProgram(context, 'wpf', 'win-x64', () => false), path.join(full, 'Contrepoint.Wpf.exe'));
            assert.equal(downloadedProgram(context, 'wpf', 'win-x64', () => true), path.join(small, 'Contrepoint.Wpf.exe'));
        } finally {
            fs.rmSync(storage, { recursive: true, force: true });
        }
    });
});

describe('installing a release file from a fake release', () => {
    const work = fs.mkdtempSync(path.join(os.tmpdir(), 'contrepoint-app-'));
    const storage = path.join(work, 'storage');
    let server: http.Server;
    let base = '';
    let archive: Buffer;
    const slow: http.ServerResponse[] = [];

    before(async () => {
        // A Linux-style build: a folder with the .x86_64 program, packed as .tar.gz with the system's tar.
        const build = path.join(work, 'build');
        fs.mkdirSync(build, { recursive: true });
        fs.writeFileSync(path.join(build, 'Contrepoint.Godot.x86_64'), 'program');
        fs.writeFileSync(path.join(build, 'LICENSE'), 'licence');
        const tar = process.platform === 'win32' ? path.join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', 'tar.exe') : 'tar';
        const packed = path.join(work, 'app.tar.gz');
        execFileSync(tar, ['-czf', packed, '-C', build, '.']);
        archive = fs.readFileSync(packed);

        server = http.createServer((req, res) => {
            if (req.url === '/redirect/app.tar.gz') {
                res.writeHead(302, { Location: '/files/app.tar.gz' });
                res.end();
            } else if (req.url === '/files/app.tar.gz') {
                res.writeHead(200);
                res.end(archive);
            } else if (req.url === '/slow/app.tar.gz') {
                res.writeHead(200);
                res.write(archive.subarray(0, 10)); // and never finishes
                slow.push(res);
            } else {
                res.writeHead(404);
                res.end();
            }
        });
        await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', () => resolve()));
        base = `http://127.0.0.1:${(server.address() as AddressInfo).port}`;
    });

    after(() => {
        for (const res of slow) res.destroy();
        server.close();
        fs.rmSync(work, { recursive: true, force: true });
    });

    const file = () => ({
        name: 'contrepoint-godot-linux-x64-0.9.1.tar.gz', kind: 'app-godot', platform: 'linux-x64', requires: null,
        size: archive.length, sha256: crypto.createHash('sha256').update(archive).digest('hex'), url: `${base}/redirect/app.tar.gz`
    });

    it('a file whose SHA-256 does not match leaves nothing behind', async () => {
        const bad = { ...file(), sha256: sha('something else') };
        await assert.rejects(
            installRelease({ storageRoot: storage, version: '0.9.1', file: bad, host: 'godot', platform: 'linux-x64' }),
            /does not match its SHA-256/
        );
        assert.equal(installedProgram(storage, '0.9.1', bad, 'godot', 'linux-x64'), null);
        const parent = path.dirname(installFolder(storage, '0.9.1', bad));
        assert.deepEqual(fs.existsSync(parent) ? fs.readdirSync(parent) : [], []);
        fs.rmSync(parent, { recursive: true, force: true });
    });

    it('follows the redirect, checks the file, unpacks it into its version folder and finds the program', async () => {
        let lastProgress = 0;
        const program = await installRelease({
            storageRoot: storage, version: '0.9.1', file: file(), host: 'godot', platform: 'linux-x64',
            onProgress: (received) => { lastProgress = received; }
        });
        assert.equal(path.basename(program), 'Contrepoint.Godot.x86_64');
        assert.ok(program.startsWith(installFolder(storage, '0.9.1', file())));
        assert.equal(lastProgress, archive.length);

        // A second install (another window) reuses it without downloading.
        const again = await installRelease({ storageRoot: storage, version: '0.9.1', file: { ...file(), url: `${base}/missing` }, host: 'godot', platform: 'linux-x64' });
        assert.equal(again, program);
    });

    it('a folder left without its program is replaced, not kept forever', async () => {
        const version = '0.9.2';
        const folder = installFolder(storage, version, file());
        fs.mkdirSync(folder, { recursive: true });
        fs.writeFileSync(path.join(folder, 'LICENSE'), 'left over'); // the program was removed
        const program = await installRelease({ storageRoot: storage, version, file: file(), host: 'godot', platform: 'linux-x64' });
        assert.equal(path.basename(program), 'Contrepoint.Godot.x86_64');
        fs.rmSync(path.join(storage, 'app', version), { recursive: true, force: true });
    });

    it('more bytes than the manifest says stops the download and leaves nothing behind', async () => {
        const version = '0.9.3';
        const short = { ...file(), size: archive.length - 1 };
        await assert.rejects(
            installRelease({ storageRoot: storage, version, file: short, host: 'godot', platform: 'linux-x64' }),
            /more than the expected/
        );
        const parent = path.join(storage, 'app', version);
        assert.deepEqual(fs.existsSync(parent) ? fs.readdirSync(parent) : [], []);
        fs.rmSync(parent, { recursive: true, force: true });
    });

    it('Cancel aborts a download that is still arriving', async () => {
        const version = '0.9.4';
        const listeners: (() => void)[] = [];
        const token = {
            isCancellationRequested: false,
            onCancellationRequested: (listener: () => void) => { listeners.push(listener); return { dispose() { } }; }
        };
        const cancel = () => { token.isCancellationRequested = true; listeners.forEach((l) => l()); };
        await assert.rejects(
            installRelease({
                storageRoot: storage, version, file: { ...file(), url: `${base}/slow/app.tar.gz` }, host: 'godot', platform: 'linux-x64',
                token, onProgress: () => cancel()
            }),
            /cancelled/
        );
        const parent = path.join(storage, 'app', version);
        assert.deepEqual(fs.existsSync(parent) ? fs.readdirSync(parent) : [], []);
        fs.rmSync(parent, { recursive: true, force: true });
    });

    it('a token that can only be polled stops a stalled download (no onCancellationRequested)', async () => {
        const stalled = http.createServer((_req, res) => { res.writeHead(200, { 'Content-Length': '100000' }); res.write(Buffer.alloc(100)); });
        await new Promise<void>((resolve) => stalled.listen(0, '127.0.0.1', () => resolve()));
        const dest = path.join(work, 'polled.bin');
        const token = { isCancellationRequested: false };
        try {
            const started = Date.now();
            const download = downloadFile(`http://127.0.0.1:${(stalled.address() as AddressInfo).port}/x`, dest,
                (received) => { if (received > 0) setTimeout(() => { token.isCancellationRequested = true; }, 50); }, token);
            await assert.rejects(download, /the download was cancelled/);
            assert.ok(Date.now() - started < 2500, 'cancelled within about two seconds');
        } finally {
            stalled.closeAllConnections();
            stalled.close();
        }
    });

    it('a missing file fails with the address and status', async () => {
        await assert.rejects(fetchText(`${base}/nothing.json`), /HTTP 404/);
    });

    it('Cancel pressed while unpacking installs nothing and returns no program', async () => {
        const version = '0.9.3';
        const parent = path.dirname(installFolder(storage, version, file()));
        // Turns true once the partial folder exists, that is while the archive is being unpacked.
        const token = { get isCancellationRequested() { return fs.existsSync(parent) && fs.readdirSync(parent).some((n) => n.includes('.partial-')); } };
        await assert.rejects(
            installRelease({ storageRoot: storage, version, file: file(), host: 'godot', platform: 'linux-x64', token }),
            /the download was cancelled/
        );
        assert.equal(installedProgram(storage, version, file(), 'godot', 'linux-x64'), null);
        assert.deepEqual(fs.readdirSync(parent), []);
        fs.rmSync(path.join(storage, 'app', version), { recursive: true, force: true });
    });

    it('keeps only the current and the previous downloaded version', () => {
        for (const version of ['0.8.0', '0.9.0']) fs.mkdirSync(path.join(storage, 'app', version), { recursive: true });
        assert.deepEqual(removeOldVersions(storage, '0.9.1'), ['0.8.0']);
        assert.deepEqual(fs.readdirSync(path.join(storage, 'app')).sort(), ['0.9.0', '0.9.1']);
    });

    it('unpacks a Windows .zip with the system tar (Windows only)', { skip: process.platform !== 'win32' }, async () => {
        const build = path.join(work, 'wpf-build');
        fs.mkdirSync(build, { recursive: true });
        fs.writeFileSync(path.join(build, 'Contrepoint.Wpf.exe'), 'exe');
        const zip = path.join(work, 'wpf.zip');
        execFileSync('powershell.exe', ['-NoProfile', '-Command', `Compress-Archive -Path '${build}\*' -DestinationPath '${zip}'`]);
        const bytes = fs.readFileSync(zip);
        const zipServer = http.createServer((_req, res) => { res.writeHead(200); res.end(bytes); });
        await new Promise<void>((resolve) => zipServer.listen(0, '127.0.0.1', () => resolve()));
        try {
            const program = await installRelease({
                storageRoot: storage, version: '0.9.1', host: 'wpf', platform: 'win-x64',
                file: {
                    name: 'contrepoint-wpf-win-x64-0.9.1.zip', kind: 'app-wpf', platform: 'win-x64', requires: null, size: bytes.length,
                    sha256: crypto.createHash('sha256').update(bytes).digest('hex'),
                    url: `http://127.0.0.1:${(zipServer.address() as AddressInfo).port}/wpf.zip`
                }
            });
            assert.equal(path.basename(program), 'Contrepoint.Wpf.exe');
        } finally {
            zipServer.close();
        }
    });

    it('finds the program on Windows by its name', () => {
        const folder = path.join(work, 'win');
        fs.mkdirSync(path.join(folder, 'sub'), { recursive: true });
        fs.writeFileSync(path.join(folder, 'sub', 'Contrepoint.Wpf.exe'), '');
        assert.equal(findProgram(folder, 'wpf', 'win-x64'), path.join(folder, 'sub', 'Contrepoint.Wpf.exe'));
        assert.equal(findProgram(folder, 'godot', 'win-x64'), null);
    });
});
