import './setup';
import { describe, it, before, after } from 'node:test';
import * as assert from 'node:assert/strict';
import * as crypto from 'crypto';
import * as fs from 'fs';
import * as http from 'http';
import * as os from 'os';
import * as path from 'path';
import { ChildProcess, execFileSync, spawn } from 'child_process';
import { AddressInfo } from 'net';
import {
    DownloadOffer, ReleaseManifest, currentPlatform, describeFile, fileUrl, findProgram, hasDesktopRuntime, highestOlderVersion,
    installFolder, installedFolders, isAllowedUrl, isVersion, manifestUrl, offerDetail, offerLogLines, offerTitle, parseManifest,
    releaseBaseUrl, releasePageUrl, selectFile, verifiedLogLines, verifiedMessage
} from '../launcher/appRelease';
import {
    downloadFile, fetchText, hasRunningProgram, installRelease, installedProgram, otherEditorRoots, previousInstalledVersion,
    removeOldVersions, sharedRoot
} from '../launcher/appInstall';
import { downloadedProgram } from '../launcher/appDownload';

/** Starts a copy of PING.EXE at `program` (a running app's stand-in, Windows only), from another folder. */
async function startCopyOfPing(program: string): Promise<ChildProcess> {
    fs.mkdirSync(path.dirname(program), { recursive: true });
    fs.copyFileSync(path.join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', 'PING.EXE'), program);
    const child = spawn(program, ['-n', '30', '127.0.0.1'], { cwd: os.tmpdir(), stdio: 'ignore' });
    // Its program counts as running once Windows has loaded it.
    const deadline = Date.now() + 30_000;
    while (!hasRunningProgram(path.dirname(program)) && Date.now() < deadline) await new Promise((resolve) => setTimeout(resolve, 20));
    return child;
}

async function stop(child: ChildProcess): Promise<void> {
    if (child.exitCode !== null) return;
    const exited = new Promise((resolve) => child.once('exit', resolve));
    child.kill();
    await exited;
}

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
        assert.equal(selectFile(release, 'terminal', 'win-x64', true)?.name, 'small.zip');
        assert.equal(selectFile(release, 'terminal', 'linux-x64', false)?.name, 'g-linux.tar.gz');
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

    it('names the highest older version as the one an update replaces', () => {
        assert.equal(highestOlderVersion(['0.8.5', '0.9.0', '0.10.0', 'notes'], '0.9.1'), '0.9.0');
        assert.equal(highestOlderVersion(['0.9.1', '0.10.0'], '0.9.1'), null);
        assert.equal(highestOlderVersion([], '0.9.1'), null);
        assert.equal(highestOlderVersion(['0.8.5', '0.9.0.bak'], '0.9.1'), '0.8.5', 'a copy beside a version is not one');
    });

    it('reads a version folder name as the C# host does: major.minor.patch, a pre-release, build metadata', () => {
        for (const name of ['1.0.3', '10.20.30', '1.0.3-rc.1', '1.0.3+abc', '1.0.3-rc.1+abc']) {
            assert.ok(isVersion(name), name);
        }
        for (const name of ['1.0.3.bak', '1.0.3.4', '1.0', '1.0.3-', 'v1.0.3', '1.0.3 copy', 'notes']) {
            assert.ok(!isVersion(name), name);
        }
    });

    it('links the GitHub release page, not the file, and a fake release by its version folder', () => {
        assert.equal(releasePageUrl('https://github.com/drealform/contrepoint/releases/download', '0.9.1'),
            'https://github.com/drealform/contrepoint/releases/tag/v0.9.1');
        assert.equal(releasePageUrl('http://localhost:9/rel/', '0.9.1'), 'http://localhost:9/rel/v0.9.1');
    });

    describe('the download question and the verified notice', () => {
        const sha256 = 'a'.repeat(12) + 'b'.repeat(52);
        const release = { ...manifest([{ name: 'contrepoint-wpf-win-x64-0.9.1.zip', size: 72.4 * 1024 * 1024, sha256 }]), commit: '0123456789abcdef0123456789abcdef01234567' };
        const offer = (previousVersion: string | null, kind = 'app-wpf'): DownloadOffer => ({
            version: '0.9.1', manifest: release,
            file: { ...release.files[0], kind, url: 'https://github.com/drealform/contrepoint/releases/download/v0.9.1/contrepoint-wpf-win-x64-0.9.1.zip' },
            folder: path.join('C:\\storage', 'app', '0.9.1', 'app-wpf-win-x64'),
            releasePage: 'https://github.com/drealform/contrepoint/releases/tag/v0.9.1',
            previousVersion
        });

        it('asks a first install as a download and an update as an update', () => {
            assert.equal(offerTitle(offer(null)), 'Download the Contrepoint app 0.9.1?');
            assert.equal(offerTitle(offer('0.9.0')), 'Update the Contrepoint app from 0.9.0 to 0.9.1?');
        });

        it('says only which app, version, size, the release and the checked SHA-256, in short forms', () => {
            assert.equal(offerDetail(offer(null)), [
                'Windows app 0.9.1, 72.4 MB.',
                "It comes from the project's GitHub release v0.9.1 (commit 0123456).",
                'Its SHA-256 (aaaaaaaaaaaa…) is checked before the app runs.'
            ].join('\n'));
            assert.match(offerDetail(offer(null, 'app-godot')), /^Cross-platform app 0\.9\.1, 72\.4 MB\./);
            const detail = offerDetail(offer('0.9.0'));
            for (const long of [sha256, release.commit, 'releases/download', 'storage', 'gh attestation']) {
                assert.ok(!detail.includes(long), long);
            }
        });

        it('logs the full addresses, folder, hash and attestation command', () => {
            const lines = offerLogLines(offer('0.9.0')).join('\n');
            assert.match(lines, /update from 0\.9\.0 offered/);
            for (const full of [
                'https://github.com/drealform/contrepoint/releases/download/v0.9.1/contrepoint-wpf-win-x64-0.9.1.zip',
                'https://github.com/drealform/contrepoint/releases/tag/v0.9.1', release.sourceUrl,
                path.join('C:\\storage', 'app', '0.9.1', 'app-wpf-win-x64'), sha256,
                'gh attestation verify contrepoint-wpf-win-x64-0.9.1.zip --repo drealform/contrepoint'
            ]) {
                assert.ok(lines.includes(full), full);
            }
        });

        it('says a verified download in one sentence and logs its proof', () => {
            assert.equal(verifiedMessage('0.9.1'), 'Contrepoint 0.9.1 downloaded and verified: its SHA-256 matches the release. Starting the app…');
            const lines = verifiedLogLines(offer(null)).join('\n');
            for (const full of [sha256, release.commit, release.sourceUrl, 'releases/download/v0.9.1/', 'gh attestation verify']) {
                assert.ok(lines.includes(full), full);
            }
        });
    });

    it('keeps the app in the folder every editor shares, the one the app logs use', () => {
        assert.equal(sharedRoot('win32', { LOCALAPPDATA: 'C:\\Users\\u\\AppData\\Local' }, 'C:\\Users\\u'), 'C:\\Users\\u\\AppData\\Local\\Contrepoint');
        assert.equal(sharedRoot('win32', {}, 'C:\\Users\\u'), 'C:\\Users\\u\\AppData\\Local\\Contrepoint');
        assert.equal(sharedRoot('darwin', {}, '/Users/u'), '/Users/u/Library/Application Support/Contrepoint');
        assert.equal(sharedRoot('linux', {}, '/home/u'), '/home/u/.local/share/Contrepoint');
        assert.equal(sharedRoot('linux', { XDG_DATA_HOME: '/data' }, '/home/u'), '/data/Contrepoint');
    });

    it('knows the other editors\' own app folders of 1.0.2 and before', () => {
        assert.deepEqual(otherEditorRoots('C:\\L\\Contrepoint', 'win32'), ['C:\\L\\Contrepoint\\VisualStudio', 'C:\\L\\Contrepoint\\Neovim']);
        assert.deepEqual(otherEditorRoots('/home/u/.local/share/Contrepoint', 'linux', {}, '/home/u'), ['/home/u/.local/share/nvim/contrepoint']);
        assert.deepEqual(otherEditorRoots('/data/Contrepoint', 'darwin', { XDG_DATA_HOME: '/data' }, '/Users/u'), ['/data/nvim/contrepoint']);
    });

    it('lists the small WPF build only while the desktop runtime is installed, best first', () => {
        assert.deepEqual(installedFolders('wpf', 'win-x64', true), ['app-wpf-small-win-x64', 'app-wpf-win-x64']);
        assert.deepEqual(installedFolders('wpf', 'win-x64', false), ['app-wpf-win-x64']);
        assert.deepEqual(installedFolders('godot', 'linux-x64', false), ['app-godot-linux-x64']);
        assert.deepEqual(installedFolders('wpf', 'linux-x64', true), []);
        // The terminal is in every download: whichever is there.
        assert.deepEqual(installedFolders('terminal', 'win-x64', true), ['app-wpf-small-win-x64', 'app-wpf-win-x64', 'app-godot-win-x64']);
        assert.deepEqual(installedFolders('terminal', 'macos', false), ['app-godot-macos']);
    });

    it('does not reuse a downloaded small WPF build once the desktop runtime is gone', () => {
        const work = fs.mkdtempSync(path.join(os.tmpdir(), 'contrepoint-cached-'));
        const shared = path.join(work, 'shared');
        try {
            const context = { globalStorageUri: { fsPath: path.join(work, 'storage') }, extension: { packageJSON: { version: '0.9.1' } } } as any;
            const small = path.join(shared, 'app', '0.9.1', 'app-wpf-small-win-x64');
            fs.mkdirSync(small, { recursive: true });
            fs.writeFileSync(path.join(small, 'Contrepoint.Wpf.exe'), 'program');
            assert.equal(downloadedProgram(context, 'wpf', 'win-x64', () => true, shared), path.join(small, 'Contrepoint.Wpf.exe'));
            assert.equal(downloadedProgram(context, 'wpf', 'win-x64', () => false, shared), null);

            const full = path.join(shared, 'app', '0.9.1', 'app-wpf-win-x64');
            fs.mkdirSync(full, { recursive: true });
            fs.writeFileSync(path.join(full, 'Contrepoint.Wpf.exe'), 'program');
            assert.equal(downloadedProgram(context, 'wpf', 'win-x64', () => false, shared), path.join(full, 'Contrepoint.Wpf.exe'));
            assert.equal(downloadedProgram(context, 'wpf', 'win-x64', () => true, shared), path.join(small, 'Contrepoint.Wpf.exe'));
            assert.deepEqual(fs.readdirSync(path.join(shared, 'app', '0.9.1')).sort(), ['app-wpf-small-win-x64', 'app-wpf-win-x64'], 'no marker is written');
        } finally {
            fs.rmSync(work, { recursive: true, force: true });
        }
    });

    it('moves a build from the extension storage of 1.0.2 into the shared folder, or uses it where it is', () => {
        const work = fs.mkdtempSync(path.join(os.tmpdir(), 'contrepoint-adopt-'));
        const shared = path.join(work, 'shared');
        const storage = path.join(work, 'storage');
        try {
            const context = { globalStorageUri: { fsPath: storage }, extension: { packageJSON: { version: '0.9.1' } } } as any;
            const old = path.join(storage, 'app', '0.9.1', 'app-godot-win-x64');
            fs.mkdirSync(old, { recursive: true });
            fs.writeFileSync(path.join(old, 'Contrepoint.Godot.exe'), 'program');
            const moved = path.join(shared, 'app', '0.9.1', 'app-godot-win-x64', 'Contrepoint.Godot.exe');
            assert.equal(downloadedProgram(context, 'godot', 'win-x64', () => false, shared), moved);
            assert.deepEqual(fs.readdirSync(path.join(shared, 'app', '0.9.1')), ['app-godot-win-x64']);
            assert.equal(fs.existsSync(path.join(storage, 'app', '0.9.1')), false, 'the emptied version folder goes');
            assert.equal(downloadedProgram(context, 'godot', 'win-x64', () => false, shared), moved);

        } finally {
            fs.rmSync(work, { recursive: true, force: true });
        }
    });

    it('starts a build whose app runs where it is, and moves it once it has stopped', { skip: process.platform !== 'win32' }, async () => {
        const work = fs.mkdtempSync(path.join(os.tmpdir(), 'contrepoint-adopt-busy-'));
        const shared = path.join(work, 'shared');
        const storage = path.join(work, 'storage');
        const context = { globalStorageUri: { fsPath: storage }, extension: { packageJSON: { version: '0.9.1' } } } as any;
        const old = path.join(storage, 'app', '0.9.1', 'app-godot-win-x64', 'Contrepoint.Godot.exe');
        const running = await startCopyOfPing(old);
        try {
            assert.ok(hasRunningProgram(path.dirname(old)));
            assert.equal(downloadedProgram(context, 'godot', 'win-x64', () => false, shared), old);
        } finally {
            await stop(running);
        }
        try {
            assert.equal(hasRunningProgram(path.dirname(old)), false);
            assert.equal(downloadedProgram(context, 'godot', 'win-x64', () => false, shared),
                path.join(shared, 'app', '0.9.1', 'app-godot-win-x64', 'Contrepoint.Godot.exe'));
        } finally {
            fs.rmSync(work, { recursive: true, force: true });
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
            installRelease({
                storageRoot: storage, version: '0.9.1', file: bad, host: 'godot', platform: 'linux-x64',
                onVerified: () => assert.fail('not verified')
            }),
            /does not match its SHA-256/
        );
        assert.equal(installedProgram(storage, '0.9.1', bad, 'godot', 'linux-x64'), null);
        const parent = path.dirname(installFolder(storage, '0.9.1', bad));
        assert.deepEqual(fs.existsSync(parent) ? fs.readdirSync(parent) : [], []);
        fs.rmSync(parent, { recursive: true, force: true });
    });

    it('follows the redirect, checks the file, unpacks it into its version folder and finds the program', async () => {
        let lastProgress = 0;
        let verified = 0;
        const program = await installRelease({
            storageRoot: storage, version: '0.9.1', file: file(), host: 'godot', platform: 'linux-x64',
            onProgress: (received) => { lastProgress = received; }, onVerified: () => { verified++; }
        });
        assert.equal(verified, 1);
        assert.equal(path.basename(program), 'Contrepoint.Godot.x86_64');
        assert.ok(program.startsWith(installFolder(storage, '0.9.1', file())));
        assert.equal(lastProgress, archive.length);

        // A second install (another window) reuses it without downloading.
        const again = await installRelease({
            storageRoot: storage, version: '0.9.1', file: { ...file(), url: `${base}/missing` }, host: 'godot', platform: 'linux-x64',
            onVerified: () => { verified++; }
        });
        assert.equal(again, program);
        assert.equal(verified, 1, 'a reused install is not a verified download');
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
            const download = downloadFile(`http://127.0.0.1:${(stalled.address() as AddressInfo).port}/x`, dest,
                (received) => { if (received > 0) setTimeout(() => { token.isCancellationRequested = true; }, 50); }, token);
            await assert.rejects(download, /the download was cancelled/);
            // That it ends at all is the token's doing: the server never sends the rest.
        } finally {
            stalled.closeAllConnections();
            stalled.close();
        }
    });

    it('a missing file fails with the address and status', async () => {
        await assert.rejects(fetchText(`${base}/nothing.json`), /HTTP 404/);
    });

    it('an older version with an app in it makes the download an update; an empty one does not', () => {
        const root = path.join(work, 'previous');
        const older = path.join(work, 'previous-own');
        assert.equal(previousInstalledVersion([root, older], '0.9.1'), null);
        fs.mkdirSync(path.join(root, 'app', '0.8.0', 'app-wpf-win-x64'), { recursive: true });
        fs.mkdirSync(path.join(root, 'app', '0.9.0'), { recursive: true }); // left empty by a failed download
        fs.mkdirSync(path.join(root, 'app', '0.9.1', 'app-wpf-win-x64'), { recursive: true });
        fs.mkdirSync(path.join(root, 'app', '1.0.0', 'app-wpf-win-x64'), { recursive: true });
        assert.equal(previousInstalledVersion([root, older], '0.9.1'), '0.8.0');
        // Leftovers of any editor's unpack (VS Code's <build>.partial-x, Visual Studio's .partial-x, Neovim's <build>.old…).
        fs.mkdirSync(path.join(root, 'app', '0.9.0', 'app-wpf-win-x64.partial-1-2'));
        fs.mkdirSync(path.join(root, 'app', '0.9.0', '.partial-ab'));
        fs.mkdirSync(path.join(root, 'app', '0.9.0', 'app-wpf-win-x64.old0a1b'));
        assert.equal(previousInstalledVersion([root, older], '0.9.1'), '0.8.0');
        // An app in the extension's own storage of 1.0.2 and before counts too.
        fs.mkdirSync(path.join(older, 'app', '0.8.5', 'app-godot-win-x64'), { recursive: true });
        assert.equal(previousInstalledVersion([root, older], '0.9.1'), '0.8.5');
        fs.mkdirSync(path.join(root, 'app', '0.9.0', 'app-godot-win-x64'));
        assert.equal(previousInstalledVersion([root, older], '0.9.1'), '0.9.0');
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

    /** A version folder holding a build, under `root`/app. */
    const withApp = (root: string, version: string) => fs.mkdirSync(path.join(root, 'app', version, 'app-godot-win-x64'), { recursive: true });

    it('keeps the current version and the newest older one across the shared and every old folder, and writes no marker', () => {
        const shared = path.join(work, 'clean-shared');
        const own = path.join(work, 'clean-own'); // the extension storage of 1.0.2
        const visualStudio = path.join(shared, 'VisualStudio');
        const neovim = path.join(shared, 'Neovim');
        withApp(visualStudio, '1.0.1');
        withApp(own, '1.0.1');
        withApp(neovim, '1.0.2');
        withApp(own, '1.0.3');
        withApp(shared, '1.0.4');
        withApp(shared, '2.0.0'); // newer: kept for when the extension upgrades again
        fs.mkdirSync(path.join(shared, 'app', '.remove-0.6.0-1-2', 'x'), { recursive: true }); // an unfinished removal
        fs.mkdirSync(path.join(shared, 'app', 'notes'));
        withApp(shared, '1.0.0.bak'); // a copy beside a version: not a version, never removed
        assert.deepEqual(removeOldVersions([shared, own, visualStudio, neovim], '1.0.4').sort(), ['1.0.1', '1.0.2']);
        assert.deepEqual(fs.readdirSync(path.join(shared, 'app')).sort(), ['1.0.0.bak', '1.0.4', '2.0.0', 'notes']);
        assert.deepEqual(fs.readdirSync(path.join(own, 'app')), ['1.0.3']);
        assert.deepEqual(fs.readdirSync(path.join(visualStudio, 'app')), []);
        assert.deepEqual(fs.readdirSync(path.join(neovim, 'app')), []);
        for (const version of ['1.0.4', '2.0.0']) assert.deepEqual(fs.readdirSync(path.join(shared, 'app', version)), ['app-godot-win-x64']);
        assert.deepEqual(fs.readdirSync(path.join(own, 'app', '1.0.3')), ['app-godot-win-x64']);
    });

    it('compares versions as numbers, and an older folder without an app is not the one kept', () => {
        const shared = path.join(work, 'clean-numbers');
        withApp(shared, '1.0.2');
        withApp(shared, '1.0.9');
        fs.mkdirSync(path.join(shared, 'app', '1.0.10-rc.1'), { recursive: true }); // left empty by a failed download
        withApp(shared, '1.0.10');
        assert.deepEqual(removeOldVersions([shared], '1.0.10').sort(), ['1.0.10-rc.1', '1.0.2']);
        assert.deepEqual(fs.readdirSync(path.join(shared, 'app')).sort(), ['1.0.10', '1.0.9']);
    });

    it('keeps an old version whose app runs (Windows: a running copy of PING.EXE)', { skip: process.platform !== 'win32' }, async () => {
        const shared = path.join(work, 'clean-busy');
        const neovim = path.join(shared, 'Neovim');
        withApp(shared, '1.0.1');
        withApp(shared, '1.0.3');
        const program = path.join(neovim, 'app', '1.0.2', 'app-godot-win-x64', 'Contrepoint.Godot.exe');
        const running = await startCopyOfPing(program);
        try {
            assert.deepEqual(removeOldVersions([shared, neovim], '1.0.4'), ['1.0.1']);
            assert.ok(fs.existsSync(program));
        } finally {
            await stop(running);
        }
        assert.deepEqual(removeOldVersions([shared, neovim], '1.0.4'), ['1.0.2']);
        assert.deepEqual(fs.readdirSync(path.join(shared, 'app')), ['1.0.3']);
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
        assert.equal(findProgram(folder, 'terminal', 'win-x64'), null, 'an app of before 1.1.0 has no terminal');
        fs.writeFileSync(path.join(folder, 'sub', 'Contrepoint.Terminal.exe'), '');
        assert.equal(findProgram(folder, 'terminal', 'win-x64'), path.join(folder, 'sub', 'Contrepoint.Terminal.exe'));
    });
});
