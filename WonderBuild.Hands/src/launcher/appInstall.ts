import * as crypto from 'crypto';
import * as fs from 'fs';
import * as http from 'http';
import * as https from 'https';
import * as os from 'os';
import * as path from 'path';
import { Transform } from 'stream';
import { pipeline } from 'stream/promises';
import { execFile } from 'child_process';
import { AppHost, AppPlatform, ReleaseFile, findProgram, highestOlderVersion, installFolder, isAllowedUrl, isVersion } from './appRelease';
import { logger } from '../core/logger';

/**
 * Fetching, checking and unpacking a release file, with no VS Code API. A file is
 * downloaded beside its folder, its size and SHA-256 checked against the manifest before anything is unpacked, unpacked
 * with the system's tar into a partial folder, and only then renamed into place: a failed or cancelled install leaves
 * nothing in the version folder, and a second window finds the finished copy.
 */

const MAX_REDIRECTS = 5;

/** How often a token that cannot notify (no onCancellationRequested) is checked during a download. */
const CANCEL_POLL_MS = 200;

/** VS Code's CancellationToken, or anything shaped like it. */
export interface Cancellation {
    readonly isCancellationRequested: boolean;
    onCancellationRequested?: (listener: () => void) => { dispose(): void };
}

/** The most a manifest may be: it lists a few files. */
const MAX_MANIFEST_BYTES = 1024 * 1024;

/** Opens a URL, following redirects (GitHub sends release files from another host); HTTPS only, but for localhost. */
function open(url: string, redirects: number = 0, signal?: AbortSignal): Promise<http.IncomingMessage> {
    return new Promise((resolve, reject) => {
        if (!isAllowedUrl(url)) {
            reject(new Error(`refused to download from ${url}: not HTTPS`));
            return;
        }
        const client = url.startsWith('https:') ? https : http;
        const request = client.get(url, { headers: { 'User-Agent': 'Contrepoint-Hands' }, signal }, (response) => {
            const status = response.statusCode ?? 0;
            if (status >= 300 && status < 400 && response.headers.location) {
                response.resume();
                if (redirects >= MAX_REDIRECTS) {
                    reject(new Error(`too many redirects from ${url}`));
                    return;
                }
                resolve(open(new URL(response.headers.location, url).toString(), redirects + 1, signal));
                return;
            }
            if (status !== 200) {
                response.resume();
                reject(new Error(`${url} answered HTTP ${status}`));
                return;
            }
            resolve(response);
        });
        request.setTimeout(30000, () => request.destroy(new Error(`no answer from ${url} within 30 s`)));
        request.on('error', reject);
    });
}

export async function fetchText(url: string, maxBytes: number = MAX_MANIFEST_BYTES): Promise<string> {
    const response = await open(url);
    const chunks: Buffer[] = [];
    let received = 0;
    for await (const chunk of response) {
        received += (chunk as Buffer).length;
        if (received > maxBytes) {
            response.destroy();
            throw new Error(`${url} is larger than ${maxBytes} bytes`);
        }
        chunks.push(chunk as Buffer);
    }
    return Buffer.concat(chunks).toString('utf8');
}

/**
 * Downloads to <paramref name="dest"/>, reporting bytes so far; returns the file's SHA-256 (lowercase hex). Cancel
 * aborts the request at once (also while connecting); more than <paramref name="maxBytes"/> stops it; a write error
 * (a full disk) rejects instead of hanging.
 */
export async function downloadFile(
    url: string,
    dest: string,
    onProgress: (received: number) => void,
    token?: Cancellation,
    maxBytes?: number
): Promise<string> {
    const controller = new AbortController();
    const subscription = token?.onCancellationRequested?.(() => controller.abort());
    // A token without onCancellationRequested can only be polled: poll it, so Cancel also stops a download under way
    // (including one stalled with no data arriving).
    const poll = token && !token.onCancellationRequested
        ? setInterval(() => { if (token.isCancellationRequested) controller.abort(); }, CANCEL_POLL_MS)
        : undefined;
    poll?.unref();
    if (token?.isCancellationRequested) controller.abort();
    const hash = crypto.createHash('sha256');
    let received = 0;
    const meter = new Transform({
        transform(chunk: Buffer, _encoding, callback) {
            received += chunk.length;
            if (maxBytes !== undefined && received > maxBytes) {
                callback(new Error(`more than the expected ${maxBytes} bytes arrived`));
                return;
            }
            hash.update(chunk);
            onProgress(received);
            callback(null, chunk);
        }
    });
    try {
        const response = await open(url, 0, controller.signal);
        await pipeline(response, meter, fs.createWriteStream(dest), { signal: controller.signal });
        return hash.digest('hex');
    } catch (err) {
        if (controller.signal.aborted || token?.isCancellationRequested) throw new Error('the download was cancelled');
        throw err;
    } finally {
        subscription?.dispose();
        if (poll) clearInterval(poll);
    }
}

/**
 * The system's tar: on Windows the one in System32 (bsdtar, reads zip; a Git for Windows GNU tar earlier on PATH
 * cannot), elsewhere the one on PATH (bsdtar on macOS, GNU tar on Linux, which gets .tar.gz).
 */
function tarProgram(): string {
    if (process.platform === 'win32') return path.join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', 'tar.exe');
    return 'tar';
}

export function unpack(archive: string, destination: string): Promise<void> {
    fs.mkdirSync(destination, { recursive: true });
    return new Promise((resolve, reject) => {
        execFile(tarProgram(), ['-xf', archive, '-C', destination], (err, _stdout, stderr) => {
            if (err) reject(new Error(`could not unpack ${path.basename(archive)}: ${stderr?.toString().trim() || err.message}`));
            else resolve();
        });
    });
}

export interface InstallRequest {
    storageRoot: string;
    version: string;
    file: ReleaseFile;
    host: AppHost;
    platform: AppPlatform;
    onProgress?: (received: number, total: number) => void;
    token?: Cancellation;
    /** Called once the downloaded file's size and SHA-256 matched (not when an installed copy is reused). */
    onVerified?: () => void;
}

/** The program of an installed build, or null when this version and build are not (or not fully) installed. */
export function installedProgram(storageRoot: string, version: string, file: ReleaseFile, host: AppHost, platform: AppPlatform): string | null {
    const folder = installFolder(storageRoot, version, file);
    return fs.existsSync(folder) ? findProgram(folder, host, platform) : null;
}

/** Downloads, checks and unpacks a release file; returns the program to start. Throws with the reason on failure. */
export async function installRelease(request: InstallRequest): Promise<string> {
    const { storageRoot, version, file, host, platform } = request;
    const folder = installFolder(storageRoot, version, file);
    const existing = installedProgram(storageRoot, version, file, host, platform);
    if (existing) return existing;

    const parent = path.dirname(folder);
    fs.mkdirSync(parent, { recursive: true });
    // Marked from the start, so another editor's clean-up does not take the folder while this download runs.
    markUsed(parent);
    const stamp = `${process.pid}-${Date.now()}`;
    const archive = path.join(parent, `${file.name}.${stamp}.download`);
    const partial = `${folder}.partial-${stamp}`;
    try {
        const sha256 = await downloadFile(file.url, archive, (received) => request.onProgress?.(received, file.size), request.token, file.size);
        const size = fs.statSync(archive).size;
        if (size !== file.size) throw new Error(`${file.name} arrived with ${size} bytes, expected ${file.size}`);
        if (sha256 !== file.sha256) throw new Error(`${file.name} does not match its SHA-256 (got ${sha256}, expected ${file.sha256})`);
        request.onVerified?.();

        throwIfCancelled(request.token);
        await unpack(archive, partial);
        // Cancel pressed while unpacking: nothing is installed or started (the finally removes the partial folder).
        throwIfCancelled(request.token);
        const program = findProgram(partial, host, platform);
        if (!program) throw new Error(`${file.name} holds no program to start`);
        if (platform !== 'win-x64') fs.chmodSync(program, 0o755);

        // A folder left without its program (removed by antivirus or by hand) would block every install: replace it.
        if (fs.existsSync(folder) && !findProgram(folder, host, platform)) fs.rmSync(folder, { recursive: true, force: true });
        throwIfCancelled(request.token);
        try {
            fs.renameSync(partial, folder);
        } catch (err) {
            // Another window finished the same install first: use its copy.
            const theirs = installedProgram(storageRoot, version, file, host, platform);
            if (!theirs) throw err;
            return theirs;
        }
        return findProgram(folder, host, platform)!;
    } finally {
        tryRm(archive);
        tryRm(partial);
        // A failed install leaves no marked version without an app.
        if (!hasApp(parent)) tryRm(path.join(parent, LAST_USED));
    }
}

/**
 * Removes a file or folder, logging a failure (a file in use, EBUSY or EPERM on Windows) instead of throwing, so a
 * clean-up neither hides the error that ended an install nor fails one that worked.
 */
function tryRm(target: string): void {
    try {
        fs.rmSync(target, { recursive: true, force: true });
    } catch (err) {
        logger.warn('AppInstall', `Could not remove ${target}: ${err instanceof Error ? err.message : String(err)}`);
    }
}

function throwIfCancelled(token: Cancellation | undefined): void {
    if (token?.isCancellationRequested) throw new Error('the download was cancelled');
}

/** The file in a version folder whose time says when an editor last started that version. */
export const LAST_USED = 'last-used';

/** A version no editor started for this long is removed after the next install. */
export const REMOVE_UNUSED_AFTER_MS = 30 * 24 * 60 * 60 * 1000;

/**
 * The folder every editor (VS Code, Visual Studio, Neovim) keeps the app in, under app/<version>/<build>/:
 * %LOCALAPPDATA%\Contrepoint on Windows, ~/Library/Application Support/Contrepoint on macOS, and
 * $XDG_DATA_HOME/Contrepoint (~/.local/share/Contrepoint) elsewhere: the folders the app's own logs use.
 */
export function sharedRoot(platform: NodeJS.Platform = process.platform, env: NodeJS.ProcessEnv = process.env, home: string = os.homedir()): string {
    const join = platform === 'win32' ? path.win32.join : path.posix.join;
    if (platform === 'win32') return join(env.LOCALAPPDATA || join(home, 'AppData', 'Local'), 'Contrepoint');
    if (platform === 'darwin') return join(home, 'Library', 'Application Support', 'Contrepoint');
    return join(env.XDG_DATA_HOME || join(home, '.local', 'share'), 'Contrepoint');
}

/** Touches the version folder's last-used marker. */
export function markUsed(versionFolder: string): void {
    try {
        fs.writeFileSync(path.join(versionFolder, LAST_USED), new Date().toISOString());
    } catch {
        // Not writable: the version then goes by the marker's age, and never while its app runs.
    }
}

/**
 * The program of an installed build of `version`: from the shared folder (`roots[0]`), else from an older folder
 * (`roots[1..]`: the extension's own storage up to 1.0.2), whose build is moved into the shared folder; when it cannot
 * be moved (in use, another drive) it is used where it is. `builds` are the build folders, best first. The version
 * folder the program is started from is marked as used.
 */
export function findInstalledProgram(roots: string[], version: string, builds: string[], find: (folder: string) => string | null): string | null {
    const [shared, ...older] = roots;
    const sharedVersion = path.join(shared, 'app', version);
    const programIn = (folder: string) => fs.existsSync(folder) ? find(folder) : null;
    for (const build of builds) {
        const program = programIn(path.join(sharedVersion, build));
        if (program) {
            markUsed(sharedVersion);
            return program;
        }
        for (const root of older) {
            const olderVersion = path.join(root, 'app', version);
            const found = programIn(path.join(olderVersion, build));
            if (!found) continue;
            const adopted = adopt(path.join(olderVersion, build), path.join(sharedVersion, build));
            // Moved here, or by another window first: the shared copy.
            const moved = programIn(path.join(sharedVersion, build));
            if (moved) {
                if (adopted && !hasApp(olderVersion)) tryRm(olderVersion);
                markUsed(sharedVersion);
                return moved;
            }
            markUsed(olderVersion);
            return found;
        }
    }
    return null;
}

/** Moves an older folder's build into the shared folder; false when it cannot (its app runs, another drive, already there). */
function adopt(from: string, to: string): boolean {
    if (fs.existsSync(to) || hasRunningProgram(from)) return false;
    try {
        fs.mkdirSync(path.dirname(to), { recursive: true });
        fs.renameSync(from, to);
        return true;
    } catch {
        return false;
    }
}

/**
 * Removes the versions under each root's app folder, other than `currentVersion`, that no editor started for
 * REMOVE_UNUSED_AFTER_MS: their last-used marker is older. A version without the marker gets one now, so it goes only
 * after that time. A version whose app runs stays (hasRunningProgram); the others are renamed aside first, so a deletion
 * cut short leaves no half version, and then deleted. Returns the versions removed.
 */
export function removeOldVersions(roots: string[], currentVersion: string, now: number = Date.now()): string[] {
    const removed: string[] = [];
    for (const root of roots) {
        const appRoot = path.join(root, 'app');
        let entries: fs.Dirent[];
        try {
            entries = fs.readdirSync(appRoot, { withFileTypes: true }).filter((e) => e.isDirectory());
        } catch {
            continue;
        }
        for (const { name } of entries) {
            const folder = path.join(appRoot, name);
            if (name.startsWith('.remove-')) {
                // Left by a removal that could not finish.
                try { fs.rmSync(folder, { recursive: true, force: true }); } catch { /* next time */ }
                continue;
            }
            if (name === currentVersion || !isVersion(name) || !unusedLongEnough(folder, now) || hasRunningProgram(folder)) continue;
            const aside = path.join(appRoot, `.remove-${name}-${process.pid}-${now}`);
            try {
                fs.renameSync(folder, aside);
            } catch {
                continue; // in use: an app of this version runs
            }
            try { fs.rmSync(aside, { recursive: true, force: true }); } catch { /* removed on a later clean-up */ }
            removed.push(name);
        }
    }
    return removed;
}

/** Whether the version folder's marker is older than REMOVE_UNUSED_AFTER_MS; a missing marker is written now. */
function unusedLongEnough(versionFolder: string, now: number): boolean {
    let modified: number;
    try {
        modified = fs.statSync(path.join(versionFolder, LAST_USED)).mtimeMs;
    } catch {
        markUsed(versionFolder);
        return false;
    }
    return now - modified > REMOVE_UNUSED_AFTER_MS;
}

/**
 * Whether a program in the folder runs: one that cannot be opened for writing, which Windows refuses while it runs (and
 * Linux: ETXTBSY). Renaming the folder does not tell: Windows renames a running program's folder. Programs are the .exe
 * files, Linux .x86_64 ones and those of a macOS .app (Contents/MacOS); on macOS a running program can be opened, so
 * there this never sees one.
 */
export function hasRunningProgram(folder: string): boolean {
    const programs: string[] = [];
    const walk = (dir: string, depth: number) => {
        for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
            const full = path.join(dir, entry.name);
            if (entry.isDirectory()) {
                if (depth > 0) walk(full, depth - 1);
            } else if (/\.exe$/i.test(entry.name) || entry.name.endsWith('.x86_64') || path.basename(dir) === 'MacOS') {
                programs.push(full);
            }
        }
    };
    try {
        if (!fs.existsSync(folder)) return false;
        walk(folder, 6);
    } catch {
        return true; // unreadable: not taken
    }
    for (const program of programs) {
        try {
            fs.closeSync(fs.openSync(program, 'r+'));
        } catch {
            return true;
        }
    }
    return false;
}

/**
 * Marks the version folder `program` lies in as used, when it lies in an installed version: <root>/app/<version>/… of
 * one of `roots`, or, under the shared root (`roots[0]`), an editor's own folder of before, <shared>/<editor>/app/<version>/….
 * For an app started from a path in the settings, which findInstalledProgram does not see. True when marked.
 */
export function markProgramUsed(program: string, roots: string[]): boolean {
    for (const [index, root] of roots.entries()) {
        const relative = path.relative(root, program);
        if (!relative || relative.startsWith('..') || path.isAbsolute(relative)) continue;
        const parts = relative.split(/[\\/]/);
        const app = parts.length > 2 && parts[0].toLowerCase() === 'app' ? 0
            : index === 0 && parts.length > 3 && parts[1].toLowerCase() === 'app' ? 1
            : -1;
        if (app < 0 || !isVersion(parts[app + 1])) continue;
        const versionFolder = path.join(root, ...parts.slice(0, app + 2));
        if (!fs.existsSync(versionFolder)) continue;
        markUsed(versionFolder);
        return true;
    }
    return false;
}

/**
 * The highest version below `currentVersion` with a downloaded app in it, in any of the roots' app folders, or null. A
 * version folder holding no app (a failed download leaves it empty) does not count.
 */
export function previousInstalledVersion(roots: string[], currentVersion: string): string | null {
    const installed: string[] = [];
    for (const root of roots) {
        const appRoot = path.join(root, 'app');
        if (!fs.existsSync(appRoot)) continue;
        installed.push(...fs.readdirSync(appRoot, { withFileTypes: true })
            .filter((e) => e.isDirectory() && hasApp(path.join(appRoot, e.name)))
            .map((e) => e.name));
    }
    return highestOlderVersion(installed, currentVersion);
}

/**
 * Whether a version folder holds an app: a build folder (<kind>-<platform>, no dot), not a partial unpack or leftover
 * of any editor (<build>.partial-x, .partial-x, <build>.old…).
 */
function hasApp(versionFolder: string): boolean {
    try {
        return fs.readdirSync(versionFolder, { withFileTypes: true }).some((e) => e.isDirectory() && !e.name.includes('.'));
    } catch {
        return false;
    }
}
