import * as crypto from 'crypto';
import * as fs from 'fs';
import * as http from 'http';
import * as https from 'https';
import * as path from 'path';
import { Transform } from 'stream';
import { pipeline } from 'stream/promises';
import { execFile } from 'child_process';
import { AppHost, AppPlatform, ReleaseFile, findProgram, highestOlderVersion, installFolder, isAllowedUrl, versionsToRemove } from './appRelease';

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
        fs.rmSync(archive, { force: true });
        fs.rmSync(partial, { recursive: true, force: true });
    }
}

function throwIfCancelled(token: Cancellation | undefined): void {
    if (token?.isCancellationRequested) throw new Error('the download was cancelled');
}

/** Deletes downloaded versions older than the current one but the one just before it; returns the versions removed. */
export function removeOldVersions(storageRoot: string, currentVersion: string): string[] {
    const appRoot = path.join(storageRoot, 'app');
    if (!fs.existsSync(appRoot)) return [];
    const installed = fs.readdirSync(appRoot, { withFileTypes: true }).filter((e) => e.isDirectory()).map((e) => e.name);
    const removed: string[] = [];
    for (const version of versionsToRemove(installed, currentVersion, (v) => hasApp(path.join(appRoot, v)))) {
        try {
            fs.rmSync(path.join(appRoot, version), { recursive: true, force: true });
            removed.push(version);
        } catch {
            // In use (a running app of that version): tried again after the next install.
        }
    }
    return removed;
}

/**
 * The highest version below `currentVersion` with a downloaded app in it, or null. A version folder holding no app (a
 * failed download leaves it empty) does not count.
 */
export function previousInstalledVersion(storageRoot: string, currentVersion: string): string | null {
    const appRoot = path.join(storageRoot, 'app');
    if (!fs.existsSync(appRoot)) return null;
    const installed = fs.readdirSync(appRoot, { withFileTypes: true })
        .filter((e) => e.isDirectory() && hasApp(path.join(appRoot, e.name)))
        .map((e) => e.name);
    return highestOlderVersion(installed, currentVersion);
}

function hasApp(versionFolder: string): boolean {
    try {
        return fs.readdirSync(versionFolder, { withFileTypes: true }).some((e) => e.isDirectory() && !e.name.includes('.partial-'));
    } catch {
        return false;
    }
}
