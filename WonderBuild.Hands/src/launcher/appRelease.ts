import * as path from 'path';
import * as fs from 'fs';

/**
 * The release side of "the extension downloads the app", with no VS Code API so it can be
 * tested on its own: the release's contrepoint-manifest.json (written by scripts/release-manifest.ps1), which build
 * this machine needs, where it is kept, and which program to start in it.
 */

export const DEFAULT_RELEASE_BASE_URL = 'https://github.com/drealform/contrepoint/releases/download';
export const MANIFEST_NAME = 'contrepoint-manifest.json';
/** Replaces the release address, for tests against a fake release and for trying a draft. */
export const RELEASE_BASE_ENV = 'WB_RELEASE_BASE_URL';

/** The two apps, and the terminal: a program that comes inside the download of either app. */
export type AppHost = 'wpf' | 'godot' | 'terminal';
export type AppPlatform = 'win-x64' | 'linux-x64' | 'macos';

export interface ReleaseFile {
    name: string;
    kind: string;
    platform: string;
    requires: string | null;
    size: number;
    sha256: string;
    url: string;
}

export interface ReleaseManifest {
    schema: number;
    version: string;
    tag: string;
    commit: string;
    repository: string;
    releaseUrl: string;
    sourceUrl: string;
    files: ReleaseFile[];
}

export function releaseBaseUrl(env: NodeJS.ProcessEnv = process.env): string {
    return (env[RELEASE_BASE_ENV]?.trim() || DEFAULT_RELEASE_BASE_URL).replace(/\/+$/, '');
}

export function manifestUrl(baseUrl: string, version: string): string {
    return `${baseUrl}/v${version}/${MANIFEST_NAME}`;
}

/**
 * A release file's link, built from the release address rather than taken from the manifest, so a manifest can only
 * point at files of the release it came from.
 */
export function fileUrl(baseUrl: string, version: string, name: string): string {
    return `${baseUrl}/v${version}/${encodeURIComponent(name)}`;
}

/** HTTPS, or plain HTTP to this machine only (tests). */
export function isAllowedUrl(url: string): boolean {
    try {
        const parsed = new URL(url);
        if (parsed.protocol === 'https:') return true;
        return parsed.protocol === 'http:' && (parsed.hostname === 'localhost' || parsed.hostname === '127.0.0.1');
    } catch {
        return false;
    }
}

/** Reads and checks a manifest; throws with the reason when it is not one for this version. */
export function parseManifest(text: string, expectedVersion: string): ReleaseManifest {
    let data: any;
    try {
        data = JSON.parse(text.replace(/^﻿/, ''));
    } catch {
        throw new Error('the release manifest is not valid JSON');
    }
    if (data?.schema !== 1) throw new Error(`the release manifest has an unknown schema (${data?.schema})`);
    if (data.version !== expectedVersion) throw new Error(`the release manifest is for ${data.version}, not ${expectedVersion}`);
    if (typeof data.repository !== 'string' || !/^[A-Za-z0-9_.-]+\/[A-Za-z0-9_.-]+$/.test(data.repository) || data.repository.includes('..')) {
        throw new Error('the release manifest names no owner/name repository');
    }
    if (!Array.isArray(data.files)) throw new Error('the release manifest lists no files');
    for (const file of data.files) {
        if (typeof file?.name !== 'string' || file.name.length === 0 || /[\\/]|\.\./.test(file.name)) {
            throw new Error(`the release manifest has a bad file name (${file?.name})`);
        }
        if (typeof file.sha256 !== 'string' || !/^[0-9a-f]{64}$/.test(file.sha256)) {
            throw new Error(`the release manifest has a bad SHA-256 for ${file.name}`);
        }
        if (typeof file.size !== 'number' || file.size <= 0) throw new Error(`the release manifest has a bad size for ${file.name}`);
        if (typeof file.url !== 'string' || !isAllowedUrl(file.url)) throw new Error(`the release manifest has a bad link for ${file.name}`);
    }
    return data as ReleaseManifest;
}

/** The platform names the release uses; null where no app is built (32-bit, Arm Windows or Linux). */
export function currentPlatform(platform: NodeJS.Platform = process.platform, arch: string = process.arch): AppPlatform | null {
    if (platform === 'darwin') return 'macos';
    if (arch !== 'x64') return null;
    if (platform === 'win32') return 'win-x64';
    if (platform === 'linux') return 'linux-x64';
    return null;
}

/**
 * The lowest .NET Desktop Runtime the small WPF build runs on (it rolls forward to newer majors).
 * INVARIANT: the major of ContrepointTargetFramework in Directory.Build.props, which the WPF Brain targets.
 */
export const SMALL_BUILD_RUNTIME_MAJOR = 10;

/** Whether the .NET Desktop Runtime the small WPF build needs, or a later one, is installed, from its runtime folders. */
export function hasDesktopRuntime(
    env: NodeJS.ProcessEnv = process.env,
    listDir: (dir: string) => string[] = (dir) => {
        try {
            return fs.readdirSync(dir);
        } catch {
            return []; // missing or not readable (EACCES): no runtime there
        }
    }
): boolean {
    const roots = [env.DOTNET_ROOT, env.ProgramFiles ? path.join(env.ProgramFiles, 'dotnet') : undefined]
        .filter((root): root is string => !!root && root.trim().length > 0);
    return roots.some((root) =>
        listDir(path.join(root, 'shared', 'Microsoft.WindowsDesktop.App')).some((version) => {
            const major = Number.parseInt(version.split('.')[0], 10);
            return Number.isFinite(major) && major >= SMALL_BUILD_RUNTIME_MAJOR;
        })
    );
}

/**
 * The install folders (kind-platform) a downloaded build of this host may be in, best first. The small WPF build needs
 * the .NET Desktop Runtime: without it only the standalone build is listed. Same rule as AppRelease.InstalledFolders.
 */
export function installedFolders(host: AppHost, platform: AppPlatform, desktopRuntime: boolean): string[] {
    const godot = [`app-godot-${platform}`];
    if (host === 'godot') return godot;
    const wpf = platform !== 'win-x64' ? [] : desktopRuntime ? ['app-wpf-small-win-x64', 'app-wpf-win-x64'] : ['app-wpf-win-x64'];
    return host === 'terminal' ? [...wpf, ...godot] : wpf;
}

/** The release file this machine needs, or null when the release has none for it. */
export function selectFile(manifest: ReleaseManifest, host: AppHost, platform: AppPlatform, desktopRuntime: boolean): ReleaseFile | null {
    const find = (kind: string) => manifest.files.find((file) => file.kind === kind && file.platform === platform) ?? null;
    if (host === 'godot' || (host === 'terminal' && platform !== 'win-x64')) return find('app-godot');
    if (platform !== 'win-x64') return null;
    return (desktopRuntime ? find('app-wpf-small') : null) ?? find('app-wpf');
}

export function describeFile(file: ReleaseFile): string {
    const megabytes = formatSize(file.size);
    switch (file.kind) {
        case 'app-wpf-small': return `Windows app (WPF), small: needs the .NET Desktop Runtime ${SMALL_BUILD_RUNTIME_MAJOR} or later — ${megabytes}`;
        case 'app-wpf': return `Windows app (WPF), .NET included — ${megabytes}`;
        case 'app-godot': return `Cross-platform app (Godot) — ${megabytes}`;
        default: return `${file.kind} — ${megabytes}`;
    }
}

/** Where a release file is kept unpacked: one folder per version and build. */
export function installFolder(storageRoot: string, version: string, file: ReleaseFile): string {
    return path.join(storageRoot, 'app', version, `${file.kind}-${file.platform}`);
}

/**
 * The program to start inside an unpacked build, searched (the archive layout is not assumed): the WPF or Godot exe on
 * Windows, the .x86_64 binary on Linux, the one file in Contents/MacOS of the .app on macOS; the terminal by its name,
 * beside them.
 */
export function findProgram(folder: string, host: AppHost, platform: AppPlatform): string | null {
    if (host === 'terminal') {
        const name = terminalName(platform);
        return walk(folder, 2).find((entry) => !entry.isDir && entry.name === name)?.full ?? null;
    }
    const matches = (name: string, isDir: boolean): boolean => {
        if (isDir) return false;
        if (platform === 'win-x64') return name === (host === 'wpf' ? 'Contrepoint.Wpf.exe' : 'Contrepoint.Godot.exe');
        if (platform === 'linux-x64') return name.endsWith('.x86_64');
        return false;
    };

    if (platform === 'macos') {
        for (const dir of walk(folder, 2)) {
            if (!dir.isDir || !dir.full.endsWith('.app')) continue;
            const macos = path.join(dir.full, 'Contents', 'MacOS');
            const program = fs.existsSync(macos) ? fs.readdirSync(macos).find((name) => fs.statSync(path.join(macos, name)).isFile()) : undefined;
            if (program) return path.join(macos, program);
        }
        return null;
    }
    return walk(folder, 2).find((entry) => matches(entry.name, entry.isDir))?.full ?? null;
}

export function terminalName(platform: AppPlatform): string {
    return platform === 'win-x64' ? 'Contrepoint.Terminal.exe' : 'Contrepoint.Terminal';
}

function walk(folder: string, depth: number): { name: string; full: string; isDir: boolean }[] {
    if (!fs.existsSync(folder)) return [];
    const found: { name: string; full: string; isDir: boolean }[] = [];
    for (const entry of fs.readdirSync(folder, { withFileTypes: true })) {
        const full = path.join(folder, entry.name);
        found.push({ name: entry.name, full, isDir: entry.isDirectory() });
        if (entry.isDirectory() && depth > 0) found.push(...walk(full, depth - 1));
    }
    return found;
}

/**
 * Orders versions as semantic versions: the numbers first, then a pre-release below its release (1.0.1-rc.1 < 1.0.1).
 * Build metadata (+commit) is ignored.
 */
export function compareVersions(a: string, b: string): number {
    const split = (v: string) => {
        const core = v.trim().split('+')[0];
        const dash = core.indexOf('-');
        const numbers = (dash >= 0 ? core.slice(0, dash) : core).split('.').map((n) => Number.parseInt(n, 10) || 0);
        return { numbers, pre: dash >= 0 ? core.slice(dash + 1) : null };
    };
    const pa = split(a);
    const pb = split(b);
    for (let i = 0; i < Math.max(pa.numbers.length, pb.numbers.length); i++) {
        const diff = (pa.numbers[i] ?? 0) - (pb.numbers[i] ?? 0);
        if (diff !== 0) return diff;
    }
    if (pa.pre === pb.pre) return 0;
    if (pa.pre === null) return 1;
    if (pb.pre === null) return -1;
    // As semantic versions (and AppRelease.CompareVersions in C#): part by part, numbers as numbers and below words,
    // so rc.2 < rc.10; more parts above fewer when the rest is equal.
    const xs = pa.pre.split('.');
    const ys = pb.pre.split('.');
    for (let i = 0; i < Math.min(xs.length, ys.length); i++) {
        const xn = /^\d+$/.test(xs[i]);
        const yn = /^\d+$/.test(ys[i]);
        const c = xn && yn ? Number(xs[i]) - Number(ys[i]) : xn ? -1 : yn ? 1 : xs[i] < ys[i] ? -1 : xs[i] > ys[i] ? 1 : 0;
        if (c !== 0) return c;
    }
    return xs.length - ys.length;
}

/**
 * Whether the name is a version, as AppRelease.IsVersion reads one in C#: major.minor.patch, then an optional non-empty
 * pre-release (-rc.1) and optional build metadata (+commit). "1.0.3.bak" or "1.0.3-" is not one.
 */
export function isVersion(name: string): boolean {
    return /^\d+\.\d+\.\d+(?:-[^+]+)?(?:\+.*)?$/.test(name);
}

/** The highest downloaded version below `current`, or null: an older app means the download is an update. */
export function highestOlderVersion(installed: string[], current: string): string | null {
    const older = installed.filter((v) => isVersion(v) && compareVersions(v, current) < 0).sort(compareVersions);
    return older.length > 0 ? older[older.length - 1] : null;
}

/** What the user sees: the Windows or the cross-platform app. */
export function appName(file: ReleaseFile): string {
    return file.kind === 'app-godot' ? 'Cross-platform app' : 'Windows app';
}

export function shortCommit(commit: string): string {
    return commit.slice(0, 7);
}

export function shortSha256(sha256: string): string {
    return sha256.slice(0, 12);
}

/**
 * The release page of a version: `…/releases/tag/v<version>` for a GitHub release address, else the version folder of
 * the release address (a fake release in tests, a draft). Built from the address the files come from, not the manifest.
 */
export function releasePageUrl(baseUrl: string, version: string): string {
    const base = baseUrl.replace(/\/+$/, '');
    return base.endsWith('/releases/download') ? `${base.slice(0, -'/download'.length)}/tag/v${version}` : `${base}/v${version}`;
}

/** The download offered to the user, with all it needs for the question and the log. */
export interface DownloadOffer {
    version: string;
    manifest: ReleaseManifest;
    /** The file to download, with its link built from the release address (see fileUrl). */
    file: ReleaseFile;
    folder: string;
    releasePage: string;
    /** The highest older version already downloaded, or null for a first install. */
    previousVersion: string | null;
}

/** The question's title: an update names both versions. */
export function offerTitle(offer: DownloadOffer): string {
    return offer.previousVersion
        ? `Update the Contrepoint app from ${offer.previousVersion} to ${offer.version}?`
        : `Download the Contrepoint app ${offer.version}?`;
}

/** The question's text: only what the user decides on. The rest goes to the log (offerLogLines). */
export function offerDetail(offer: DownloadOffer): string {
    const commit = shortCommit(offer.manifest.commit ?? '');
    return [
        `${appName(offer.file)} ${offer.version}, ${formatSize(offer.file.size)}.`,
        `It comes from the project's GitHub release v${offer.version}${commit ? ` (commit ${commit})` : ''}.`,
        `Its SHA-256 (${shortSha256(offer.file.sha256)}…) is checked before the app runs.`
    ].join('\n');
}

/** The full details of an offer, for the log when the question opens. */
export function offerLogLines(offer: DownloadOffer): string[] {
    return [
        `App ${offer.version}: ${offer.previousVersion ? `update from ${offer.previousVersion} offered` : 'download offered'}: ${describeFile(offer.file)}`,
        `  File: ${offer.file.url}`,
        `  Release: ${offer.releasePage}`,
        `  Source: ${offer.manifest.sourceUrl}`,
        `  Saved in: ${offer.folder}`,
        `  SHA-256: ${offer.file.sha256}`,
        `  To check where it was built: ${attestationCommand(offer)}`
    ];
}

/** Said while the app starts, right after a download whose SHA-256 matched. */
export function verifiedMessage(version: string): string {
    return `Contrepoint ${version} downloaded and verified: its SHA-256 matches the release. Starting the app…`;
}

/** The full details of a verified download, for the log. */
export function verifiedLogLines(offer: DownloadOffer): string[] {
    return [
        `App ${offer.version} downloaded and verified: its SHA-256 matches the release.`,
        `  SHA-256: ${offer.file.sha256}`,
        `  Source commit: ${offer.manifest.commit} (${offer.manifest.sourceUrl})`,
        `  Downloaded from: ${offer.file.url}`,
        `  To check where it was built: ${attestationCommand(offer)}`
    ];
}

function attestationCommand(offer: DownloadOffer): string {
    return `gh attestation verify ${offer.file.name} --repo ${offer.manifest.repository}`;
}

function formatSize(bytes: number): string {
    return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}
