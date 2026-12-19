import * as vscode from 'vscode';
import * as fs from 'fs';
import * as path from 'path';
import { logger } from '../core/logger';
import {
    AppHost, AppPlatform, DownloadOffer, ReleaseManifest, currentPlatform, findProgram, hasDesktopRuntime, installFolder,
    installedFolders, manifestUrl, fileUrl, offerDetail, offerLogLines, offerTitle, parseManifest, releaseBaseUrl,
    releasePageUrl, selectFile, verifiedLogLines, verifiedMessage
} from './appRelease';
import {
    fetchText, findInstalledProgram, installRelease, markProgramUsed, markUsed, previousInstalledVersion, removeOldVersions, sharedRoot
} from './appInstall';

/**
 * The extension downloads the app when none is found. Nothing downloads without asking:
 * before the first download of a version the user sees which app, its version and size, that it comes from the
 * project's GitHub release and that its SHA-256 is checked before it runs (an update names the version it replaces);
 * the full addresses, folder, hash and attestation command go to the log, which Details opens. The user chooses
 * Download and verify, Use an app I have, How to build it, or Cancel. The choice is kept per version (Cancel is not):
 * Hands asks again only for a new version. The app version is the extension's own, so both always speak the same
 * protocol. Right after a verified download a notification says so while the app starts.
 *
 * The app goes into the folder every editor shares (sharedRoot: %LOCALAPPDATA%\Contrepoint\app\<version> on
 * Windows), so an app another editor downloaded is used as it is. A copy in the extension's own storage (where 1.0.2
 * and before put it) is still found, and moved into the shared folder.
 */

const CHOICE_KEY_PREFIX = 'contrepoint.appDownload.';
type KeptChoice = 'download' | 'own';

const DOWNLOAD = 'Download and verify';
const USE_OWN = 'Use an app I have…';
const HOW_TO_BUILD = 'How to build it';
const DETAILS = 'Details';

/**
 * What an offer ended with: the program to start, or none. `told` says the user already saw why (they cancelled, read
 * a warning, opened the build steps), so the launcher adds no "not found" warning of its own.
 */
export interface AppOfferResult {
    program: string | null;
    told: boolean;
}

let pending: Promise<AppOfferResult> | null = null;

function extensionVersion(context: vscode.ExtensionContext): string {
    return context.extension?.packageJSON?.version ?? '0.0.0';
}

/** The extension's own storage: its app folder of 1.0.2 and before is only read (and emptied into the shared one). */
function storageRoot(context: vscode.ExtensionContext): string {
    return context.globalStorageUri.fsPath;
}

/** The app folders' roots: the shared one first, then the extension's own of 1.0.2 and before. */
function appRoots(context: vscode.ExtensionContext, shared: string = sharedRoot()): string[] {
    return [shared, storageRoot(context)];
}

/**
 * The program of a build downloaded earlier (by any editor) for this extension version, or null. Never asks or
 * downloads; a copy in the extension's own storage is moved into the shared folder, and the version folder it starts
 * from is marked as used. The small WPF build counts only while the .NET Desktop Runtime is installed; without it the
 * download offer gets the standalone one.
 */
export function downloadedProgram(
    context: vscode.ExtensionContext,
    host: AppHost,
    platform: AppPlatform | null = currentPlatform(),
    desktopRuntime: () => boolean = hasDesktopRuntime,
    shared: string = sharedRoot()
): string | null {
    if (!platform) return null;
    const runtime = host === 'wpf' && platform === 'win-x64' && desktopRuntime();
    return findInstalledProgram(appRoots(context, shared), extensionVersion(context), installedFolders(host, platform, runtime),
        (folder) => findProgram(folder, host, platform));
}

/**
 * Right before the app starts, however it was found (a path in the settings too): when it is a downloaded one, its
 * version is marked as used, so no editor's clean-up removes it.
 */
export function markStartedProgramUsed(context: vscode.ExtensionContext, program: string, shared: string = sharedRoot()): boolean {
    return markProgramUsed(program, appRoots(context, shared));
}

/**
 * No app was found: asks (or, when the user chose to download this version before, downloads again) and returns the
 * program to start, or null when there is none (cancelled, the user keeps their own app, offline, no build for this
 * system). One offer at a time: a second launch while it is open waits for the same answer.
 */
export function offerAppDownload(context: vscode.ExtensionContext, host: AppHost, log: (msg: string) => void): Promise<AppOfferResult> {
    pending ??= offer(context, host, log)
        .then(
            (program): AppOfferResult => ({ program, told: true }),
            (err): AppOfferResult => {
                if (err instanceof NotOffered) return { program: null, told: false };
                throw err;
            }
        )
        .finally(() => { pending = null; });
    return pending;
}

/** The user keeps their own app for this version and it was not found: the launcher says where to set it. */
class NotOffered extends Error {}

async function offer(context: vscode.ExtensionContext, host: AppHost, log: (msg: string) => void): Promise<string | null> {
    const version = extensionVersion(context);
    const platform = currentPlatform();
    if (!platform) {
        vscode.window.showWarningMessage(`No Contrepoint app is built for this system (${process.platform} ${process.arch}).`);
        return null;
    }

    const choiceKey = CHOICE_KEY_PREFIX + version;
    const kept = context.globalState.get<KeptChoice>(choiceKey);
    if (kept === 'own') {
        log(`App ${version}: the user chose to use their own app; it was not found, so nothing is downloaded.`);
        throw new NotOffered();
    }

    const url = manifestUrl(releaseBaseUrl(), version);
    let manifest: ReleaseManifest;
    try {
        manifest = parseManifest(await fetchText(url), version);
    } catch (err: any) {
        log(`App ${version}: could not read ${url}: ${err?.message}`);
        const pick = await vscode.window.showWarningMessage(
            `Could not get the Contrepoint app ${version}: ${err?.message}. Check your connection and try again, or use an app you have.`,
            USE_OWN
        );
        return pick === USE_OWN ? await useOwnApp(context, host, platform, choiceKey, log) : null;
    }

    const selected = selectFile(manifest, host, platform, platform === 'win-x64' && hasDesktopRuntime());
    const file = selected ? { ...selected, url: fileUrl(releaseBaseUrl(), version, selected.name) } : null;
    if (!file) {
        vscode.window.showWarningMessage(`The Contrepoint release ${version} has no ${host === 'wpf' ? 'Windows (WPF)' : 'cross-platform (Godot)'} app for this system.`);
        return null;
    }

    const offered: DownloadOffer = {
        version, manifest, file,
        folder: installFolder(sharedRoot(), version, file),
        releasePage: releasePageUrl(releaseBaseUrl(), version),
        previousVersion: previousInstalledVersion(appRoots(context), version)
    };
    if (kept !== 'download') {
        for (const line of offerLogLines(offered)) log(line);
        let choice: string | undefined;
        do {
            // Details opens the log behind the question and asks again: a modal closes on any button.
            if (choice === DETAILS) logger.show();
            choice = await vscode.window.showInformationMessage(
                offerTitle(offered), { modal: true, detail: offerDetail(offered) }, DOWNLOAD, USE_OWN, HOW_TO_BUILD, DETAILS
            );
        } while (choice === DETAILS);
        if (choice === USE_OWN) return await useOwnApp(context, host, platform, choiceKey, log);
        if (choice === HOW_TO_BUILD) {
            await vscode.env.openExternal(vscode.Uri.parse(`https://github.com/${manifest.repository}/blob/main/docs/building.md`));
            return null;
        }
        if (choice !== DOWNLOAD) return null; // Cancel: not kept, asked again next time
    }

    try {
        let verified = false;
        const program = await vscode.window.withProgress(
            { location: vscode.ProgressLocation.Notification, title: `Contrepoint app ${version}`, cancellable: true },
            async (progress, token) => {
                let reported = 0;
                progress.report({ message: 'downloading…' });
                const installed = await installRelease({
                    storageRoot: sharedRoot(), version, file, host, platform, token,
                    onVerified: () => { verified = true; },
                    onProgress: (received, total) => {
                        const percent = Math.floor((received / total) * 100);
                        if (percent > reported) {
                            progress.report({ increment: percent - reported, message: `downloading… ${percent}%` });
                            reported = percent;
                        }
                    }
                });
                progress.report({ message: 'checked and unpacked' });
                return installed;
            }
        );
        await context.globalState.update(choiceKey, 'download');
        markUsed(path.join(sharedRoot(), 'app', version));
        const removed = removeOldVersions(appRoots(context), version);
        if (removed.length > 0) log(`Removed downloaded app versions: ${removed.join(', ')}`);
        if (verified) {
            for (const line of verifiedLogLines(offered)) log(line);
            // Not awaited: the app starts while the notification shows.
            void vscode.window.showInformationMessage(verifiedMessage(version), DETAILS).then((pick) => {
                if (pick === DETAILS) logger.show();
            });
        }
        log(`App ${version} (${file.name}) ready at ${program}`);
        return program;
    } catch (err: any) {
        log(`App ${version}: install failed: ${err?.message}`);
        const pick = await vscode.window.showErrorMessage(`The Contrepoint app was not installed: ${err?.message}.`, USE_OWN);
        return pick === USE_OWN ? await useOwnApp(context, host, platform, choiceKey, log) : null;
    }
}

/** A file picker for an app the user built or downloaded; sets the matching path setting and keeps the choice. */
async function useOwnApp(
    context: vscode.ExtensionContext, host: AppHost, platform: AppPlatform, choiceKey: string, log: (msg: string) => void
): Promise<string | null> {
    const picked = await vscode.window.showOpenDialog({
        canSelectMany: false,
        canSelectFiles: true,
        canSelectFolders: platform === 'macos', // a .app is a folder
        openLabel: 'Use this app',
        filters: platform === 'win-x64' ? { 'Contrepoint app': ['exe'] } : undefined
    });
    const chosen = picked?.[0]?.fsPath;
    if (!chosen) return null;

    let program: string | null = chosen;
    if (fs.statSync(chosen).isDirectory()) {
        const macos = path.join(chosen, 'Contents', 'MacOS');
        program = chosen.endsWith('.app') && fs.existsSync(macos)
            ? (fs.readdirSync(macos).map((name) => path.join(macos, name)).find((file) => fs.statSync(file).isFile()) ?? null)
            : findProgram(chosen, host, platform);
    }
    if (!program) {
        vscode.window.showWarningMessage(`No Contrepoint app program found in ${chosen}.`);
        return null;
    }

    const setting = host === 'wpf' ? 'appExecutablePath' : 'godotAppExecutablePath';
    await vscode.workspace.getConfiguration('wb').update(setting, program, vscode.ConfigurationTarget.Global);
    await context.globalState.update(choiceKey, 'own');
    log(`Using the user's own app (wb.${setting}): ${program}`);
    return program;
}
