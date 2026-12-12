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

export type AppHost = 'wpf' | 'godot';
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
    if (host === 'godot') return [`app-godot-${platform}`];
    if (platform !== 'win-x64') return [];
    return desktopRuntime ? ['app-wpf-small-win-x64', 'app-wpf-win-x64'] : ['app-wpf-win-x64'];
}

/** The release file this machine needs, or null when the release has none for it. */
export function selectFile(manifest: ReleaseManifest, host: AppHost, platform: AppPlatform, desktopRuntime: boolean): ReleaseFile | null {
    const find = (kind: string) => manifest.files.find((file) => file.kind === kind && file.platform === platform) ?? null;
    if (host === 'godot') return find('app-godot');
    if (platform !== 'win-x64') return null;
    return (desktopRuntime ? find('app-wpf-small') : null) ?? find('app-wpf');
}

export function describeFile(file: ReleaseFile): string {
    const megabytes = `${(file.size / (1024 * 1024)).toFixed(1)} MB`;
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
 * Windows, the .x86_64 binary on Linux, the one file in Contents/MacOS of the .app on macOS.
 */
export function findProgram(folder: string, host: AppHost, platform: AppPlatform): string | null {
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

function compareVersions(a: string, b: string): number {
    const pa = a.split('.').map((n) => Number.parseInt(n, 10) || 0);
    const pb = b.split('.').map((n) => Number.parseInt(n, 10) || 0);
    for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
        const diff = (pa[i] ?? 0) - (pb[i] ?? 0);
        if (diff !== 0) return diff;
    }
    return 0;
}

/** The downloaded versions to delete: all but the current one and the highest one below it. */
export function versionsToRemove(installed: string[], current: string): string[] {
    // Only older versions: a rollback to an older extension keeps the newer build for when the user upgrades again.
    const older = installed.filter((v) => v !== current && compareVersions(v, current) < 0).sort(compareVersions);
    return older.slice(0, -1);
}
