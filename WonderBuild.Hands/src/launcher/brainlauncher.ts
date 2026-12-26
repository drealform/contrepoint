import * as vscode from 'vscode';
import * as path from 'path';
import * as fs from 'fs';
import { ChildProcess, spawn } from 'child_process';
import { BrainScope, brainScopeArgs, resolveBrainScope } from '../ipc/brainScope';
import { InspectableConfiguration, readSetting } from '../utils/settings';
import { downloadedProgram, offerAppDownload } from './appDownload';
import { AppHost, currentPlatform, findProgram, terminalName } from './appRelease';

let brainProcess: ChildProcess | null = null;
/** The VS Code terminal the terminal front end runs in, while it is open. */
let brainTerminal: vscode.Terminal | null = null;
let brainEverConnected = false;

export function markBrainConnected(): void {
    brainEverConnected = true;
}

export function hasBrainEverConnected(): boolean {
    return brainEverConnected;
}

export function isProcessAlive(pid?: number): boolean {
    if (!pid) return false;
    try {
        return process.kill(pid, 0);
    } catch (e: any) {
        return e.code === 'EPERM';
    }
}

/**
 * How long a Brain asked to close may take before it is ended: longer than its own 3-second teardown, which
 * writes the pending history and Plan.
 */
export const GRACEFUL_CLOSE_TIMEOUT_MS = 5000;

/**
 * After `window/closeBrain`: waits until the Brain has disconnected (it does so once its history is written) and
 * the Brain this window started has exited, or until the timeout. True when it closed by itself.
 */
export async function waitForGracefulClose(isConnected: () => boolean, timeoutMs: number): Promise<boolean> {
    const deadline = Date.now() + timeoutMs;
    while (isConnected() || brainTerminal !== null || (brainProcess !== null && isProcessAlive(brainProcess.pid))) {
        if (Date.now() >= deadline) return false;
        await new Promise((resolve) => setTimeout(resolve, 50));
    }
    return true;
}

/**
 * Waits until the process has exited, or until the timeout: an app asked to close is gone before another is started
 * (a second app on the same profile would find it still holding the profile). True when it exited (or none was given).
 */
export async function waitForProcessExit(
    pid: number | null | undefined,
    timeoutMs: number,
    alive: (pid: number) => boolean = isProcessAlive
): Promise<boolean> {
    if (!pid) return true;
    const deadline = Date.now() + timeoutMs;
    while (alive(pid)) {
        if (Date.now() >= deadline) return false;
        await new Promise((resolve) => setTimeout(resolve, 50));
    }
    return true;
}

/** Brings the terminal front end's terminal forward; false when it is not the app this window started. */
export function showBrainTerminal(preserveFocus = false): boolean {
    brainTerminal?.show(preserveFocus);
    return brainTerminal !== null;
}

/**
 * Finds the terminal this window's extension opened before it was restarted: VS Code restarts the extensions after an
 * update and leaves the terminals open, so the app goes on there. Called once, as the extension starts.
 */
export function findBrainTerminal(log: (msg: string) => void, terminals: readonly vscode.Terminal[] = vscode.window.terminals): void {
    const programs = [terminalName('win-x64'), terminalName('linux-x64')];
    const found = terminals.find((terminal) => {
        const shellPath = (terminal.creationOptions as vscode.TerminalOptions).shellPath;
        return terminal.exitStatus === undefined && !!shellPath && programs.includes(path.basename(shellPath));
    });
    if (brainTerminal || !found) return;
    log('The app still runs in its terminal from before the extension restarted.');
    keepTerminal(found, log);
}

/** Whether the app runs in a terminal of this window. */
export function runsInTerminal(): boolean {
    return brainTerminal !== null;
}

export function killBrainProcess(): void {
    if (brainTerminal) {
        brainTerminal.dispose();
        brainTerminal = null;
        brainEverConnected = false;
    }
    if (brainProcess && !brainProcess.killed) {
        brainProcess.kill();
        brainProcess = null;
        brainEverConnected = false;
    }
}

// Written by scripts/reinstall-extension.bat in Debug mode; absent in Release/published packages.
const DEBUG_PATH_MARKER = 'brain-debug-path.txt';

// Written by scripts/reinstall-extension.bat: the repo's Godot project folder, run from source by the Godot editor.
const GODOT_PROJECT_MARKER = 'godot-project-path.txt';

/** Environment variable holding the Godot 4 .NET editor executable (the usual name for it in Godot C# tooling). */
export const GODOT_ENV = 'GODOT';

/**
 * Passed (after Godot's `--`) to every Godot Brain Hands starts, so a Brain run by the Godot editor binary can be
 * told from the editor itself in a process list. The Brain ignores it.
 */
export const GODOT_BRAIN_ARG = '--wb-brain';

export type BrainHost = AppHost;

/** How to start the Brain: the exe, the arguments before the scope switches, and the working folder. */
export interface BrainLaunch {
    host: BrainHost;
    exe: string;
    args: string[];
    cwd: string;
}

/** Settings and environment the launch is resolved from (injectable for tests). */
export interface BrainLaunchSource {
    get(key: string): string | undefined;
    env: NodeJS.ProcessEnv;
}

function workspaceLaunchSource(): BrainLaunchSource {
    const config = vscode.workspace.getConfiguration('wb');
    return { get: key => readSetting<string>(config, key), env: process.env };
}

/** The app the settings choose; the terminal runs on every system. */
export function brainHostOf(source: BrainLaunchSource, platform: NodeJS.Platform = process.platform): BrainHost {
    if ((source.get('appKind') ?? '').trim().toLowerCase() === 'terminal') return 'terminal';
    return isGodotHost(source, platform) ? 'godot' : 'wpf';
}

/** The Godot app: when `wb.appKind` says so, and always off Windows, where the WPF app does not exist. */
export function isGodotHost(source: BrainLaunchSource, platform: NodeJS.Platform = process.platform): boolean {
    if (platform !== 'win32') return true;
    return (source.get('appKind') ?? 'wpf').trim().toLowerCase() === 'godot';
}

/**
 * The user names the app to start for the app kind in use (`wb.appExecutablePath`, or for the cross-platform app
 * `wb.godotAppExecutablePath` / `wb.godotEditorPath`): Hands cannot update that app, so it does not warn that it is old.
 */
export function usesUserSetApp(source: BrainLaunchSource = workspaceLaunchSource(), platform: NodeJS.Platform = process.platform): boolean {
    const set = (key: string) => (source.get(key) ?? '').trim().length > 0;
    if (brainHostOf(source, platform) === 'terminal') return set('appExecutablePath') || set('godotAppExecutablePath');
    return isGodotHost(source, platform) ? set('godotAppExecutablePath') || set('godotEditorPath') : set('appExecutablePath');
}

/**
 * The Brain to start: the WPF one (default), or with `wb.appKind` = "godot" the Godot one (see
 * {@link resolveGodotLaunch}).
 */
export function resolveBrainLaunch(
    context: vscode.ExtensionContext,
    log: (msg: string) => void,
    source: BrainLaunchSource = workspaceLaunchSource()
): BrainLaunch | null {
    const host = brainHostOf(source);
    if (host === 'godot') return resolveGodotLaunch(context, log, source);
    if (host === 'terminal') return resolveTerminalLaunch(context, log, source);

    const exe = resolveBrainPath(context, log);
    return exe ? { host: 'wpf', exe, args: [], cwd: path.dirname(exe) } : null;
}

/** The terminal front end: beside the app set by path, else the repository's Debug build (a development install). */
export function resolveTerminalLaunch(
    context: vscode.ExtensionContext,
    log: (msg: string) => void,
    source: BrainLaunchSource,
    platform: NodeJS.Platform = process.platform
): BrainLaunch | null {
    const name = terminalName(platform === 'win32' ? 'win-x64' : 'linux-x64');
    const folders = ['appExecutablePath', 'godotAppExecutablePath']
        .map((key) => source.get(key)?.trim())
        .filter((app): app is string => !!app)
        .map((app) => path.dirname(path.resolve(app)));
    const marker = path.join(context.extensionPath, DEBUG_PATH_MARKER);
    const repositories = [path.resolve(context.extensionPath, '..')];
    // <repo>/src/WonderBuild.Brain.Wpf/bin/Debug/Contrepoint.Wpf.exe
    if (fs.existsSync(marker)) repositories.unshift(path.resolve(fs.readFileSync(marker, 'utf8').trim(), '..', '..', '..', '..', '..'));
    folders.push(...repositories.map((repository) => path.join(repository, 'src', 'WonderBuild.Brain.Terminal', 'bin', 'Debug')));

    const exe = folders.map((folder) => path.join(folder, name)).find((candidate) => fs.existsSync(candidate));
    if (!exe) return null;
    log(`Using the terminal: ${exe}`);
    return appLaunch('terminal', exe);
}

/**
 * The Godot Brain, in this order: an exported exe set in `wb.godotAppExecutablePath`; the project run from source
 * by the Godot editor (`wb.godotEditorPath`, else the GODOT environment variable; the project from
 * `wb.godotProjectPath`, the install marker, or the repo next to a development extension); an exported exe in the
 * repo's artifacts/godot (the .exe, the .x86_64 binary or the .app, as this system runs). Running from source uses the
 * project's last C# build (build it first).
 */
export function resolveGodotLaunch(
    context: vscode.ExtensionContext,
    log: (msg: string) => void,
    source: BrainLaunchSource,
    platform: NodeJS.Platform = process.platform,
    arch: string = process.arch
): BrainLaunch | null {
    const exported = source.get('godotAppExecutablePath')?.trim();
    if (exported) {
        const resolved = path.resolve(exported);
        if (fs.existsSync(resolved)) {
            log(`Using configured Godot Brain: ${resolved}`);
            return { host: 'godot', exe: resolved, args: ['--', GODOT_BRAIN_ARG], cwd: path.dirname(resolved) };
        }
        log(`wb.godotAppExecutablePath does not exist: ${resolved}`);
    }

    const project = resolveGodotProject(context, source);
    // A source run is plausible with a checkout's project, a configured one or a development host: only then is what it
    // misses said. A user's install has none of them, even with the GODOT variable a Godot developer has set.
    const isSourceRun = !!project || !!source.get('godotProjectPath')?.trim() || context.extensionMode === vscode.ExtensionMode.Development;
    const editorSetting = source.get('godotEditorPath')?.trim();
    const editor = editorSetting || source.env[GODOT_ENV]?.trim();
    if (editor && project) {
        const resolvedEditor = path.resolve(editor);
        if (fs.existsSync(resolvedEditor)) {
            log(`Running the Godot Brain from source: ${resolvedEditor} --path ${project}`);
            return { host: 'godot', exe: resolvedEditor, args: ['--path', project, '--', GODOT_BRAIN_ARG], cwd: project };
        }
        log(`The Godot editor ${editorSetting ? 'in wb.godotEditorPath' : `in ${GODOT_ENV}`} does not exist: ${resolvedEditor}`);
    } else if (editor && isSourceRun) {
        log('No Godot project: set wb.godotProjectPath or rerun scripts/reinstall-extension.bat.');
    } else if (!editor && isSourceRun) {
        log(`No Godot editor: set wb.godotEditorPath or the ${GODOT_ENV} environment variable.`);
    }

    const appPlatform = currentPlatform(platform, arch);
    if (project && appPlatform) {
        const exportFolder = path.resolve(project, '..', '..', 'artifacts', 'godot');
        const repoExport = fs.existsSync(exportFolder) ? findProgram(exportFolder, 'godot', appPlatform) : null;
        if (repoExport) {
            log(`Using the exported Godot Brain: ${repoExport}`);
            return { host: 'godot', exe: repoExport, args: ['--', GODOT_BRAIN_ARG], cwd: path.dirname(repoExport) };
        }
    }

    return null;
}

function resolveGodotProject(context: vscode.ExtensionContext, source: BrainLaunchSource): string | null {
    const candidates: string[] = [];
    const configured = source.get('godotProjectPath')?.trim();
    if (configured) candidates.push(path.resolve(configured));

    const markerPath = path.join(context.extensionPath, GODOT_PROJECT_MARKER);
    if (fs.existsSync(markerPath)) candidates.push(fs.readFileSync(markerPath, 'utf8').trim());

    candidates.push(path.resolve(context.extensionPath, '..', 'src', 'WonderBuild.Brain.Godot'));
    return candidates.find(dir => dir.length > 0 && fs.existsSync(path.join(dir, 'project.godot'))) ?? null;
}

/**
 * Test-only opt-in: forwards the automation agent switches to the Brain when both settings are set and the user's own
 * settings allow it (`wb.allowAutomationAgent`). The e2e runner sets the two switches in its test workspace; without
 * the user's opt-in a workspace's switches are ignored, so a repository can never make the Brain load a DLL.
 */
export function resolveAutomationEnv(config: InspectableConfiguration, log: (msg: string) => void): Record<string, string> {
    const pipe = config.get<string>('automationPipe')?.trim() ?? '';
    const agent = config.get<string>('automationAgentPath')?.trim() ?? '';
    if (!pipe && !agent) {
        return {};
    }
    if (readSetting<boolean>(config, 'allowAutomationAgent') !== true) {
        log('wb.automationPipe / wb.automationAgentPath are ignored: wb.allowAutomationAgent is not on in your user settings.');
        return {};
    }
    if (!pipe || !agent) {
        throw new Error('wb.automationPipe and wb.automationAgentPath must be set together.');
    }
    return { WB_AUTOMATION_PIPE: pipe, WB_AUTOMATION_AGENT: agent };
}

export function resolveBrainPath(context: vscode.ExtensionContext, log: (msg: string) => void): string | null {
    const configPath = readSetting<string>(vscode.workspace.getConfiguration('wb'), 'appExecutablePath');
    if (configPath && configPath.trim().length > 0) {
        const resolvedConfig = path.resolve(configPath.trim());
        if (fs.existsSync(resolvedConfig)) {
            log(`Using configured binary path: ${resolvedConfig}`);
            return resolvedConfig;
        }
    }

    const prodPath = path.join(context.extensionPath, 'bin', 'Contrepoint.Wpf.exe');
    if (fs.existsSync(prodPath)) {
        return prodPath;
    }

    const markerPath = path.join(context.extensionPath, DEBUG_PATH_MARKER);
    if (fs.existsSync(markerPath)) {
        const markedExe = fs.readFileSync(markerPath, 'utf8').trim();
        if (fs.existsSync(markedExe)) {
            log(`Using Debug Brain recorded at install time: ${markedExe}`);
            return markedExe;
        }
        log(`Debug Brain recorded in ${DEBUG_PATH_MARKER} no longer exists: ${markedExe}. Rebuild or rerun scripts/reinstall-extension.bat.`);
    }

    const devPaths = [
        path.resolve(context.extensionPath, '..', 'src', 'WonderBuild.Brain.Wpf', 'bin', 'Debug', 'Contrepoint.Wpf.exe'),
        path.resolve(context.extensionPath, '..', 'bin', 'Debug', 'Contrepoint.Wpf.exe')
    ];

    for (const candidate of devPaths) {
        if (fs.existsSync(candidate)) {
            return candidate;
        }
    }

    return null;
}

export function buildBrainSpawnEnv(baseEnv: NodeJS.ProcessEnv, extras: Record<string, string>): NodeJS.ProcessEnv {
    const env: NodeJS.ProcessEnv = { ...baseEnv, ...extras };
    // VS Code's Extension Host runs with ELECTRON_RUN_AS_NODE=1; strip it so Brains and any apps they shell-execute
    // (e.g. VS Code opening Docs\manifesto.md) do not launch in Node mode.
    delete env.ELECTRON_RUN_AS_NODE;
    return env;
}

export async function launchBrainApp(
    context: vscode.ExtensionContext,
    log: (msg: string) => void,
    scope: BrainScope = resolveBrainScope()
): Promise<boolean> {
    if (brainTerminal) {
        log('The terminal is already open.');
        brainTerminal.show();
        return true;
    }
    if (brainProcess) {
        if (isProcessAlive(brainProcess.pid)) {
            log(`Brain process is already running (PID: ${brainProcess.pid}).`);
            return true;
        }
        log(`Brain process (PID: ${brainProcess.pid}) is no longer alive. Re-spawning...`);
        brainProcess = null;
    }

    const source = workspaceLaunchSource();
    const host = brainHostOf(source);
    // Settings and development builds first; then an app downloaded for this version; only then the download question.
    let launch = resolveBrainLaunch(context, log, source);
    if (!launch || !fs.existsSync(launch.exe)) {
        const downloaded = downloadedProgram(context, host);
        const offered = downloaded ? { program: downloaded, told: false } : await offerAppDownload(context, host, log);
        launch = offered.program ? appLaunch(host, offered.program) : null;
        const started = brainProcess as ChildProcess | null; // set meanwhile by a second launch
        if (launch && started && isProcessAlive(started.pid)) return true;
        if (!launch && offered.told) {
            log('No app to start: the user cancelled or was already told why.');
            return false;
        }
    }
    if (!launch || !fs.existsSync(launch.exe)) {
        const errorMsg = host === 'terminal'
            ? 'The Contrepoint terminal was not found. It comes with the app: build src/WonderBuild.Brain.Terminal, or set wb.appExecutablePath to an app that has it beside it.'
            : host === 'godot'
            ? `The cross-platform app (Godot) was not found. Set wb.godotEditorPath or the ${GODOT_ENV} environment variable (and build the Godot project), or wb.godotAppExecutablePath.`
            : 'The Windows app (WPF) was not found. Build the WPF project or set wb.appExecutablePath.';
        log(`ERROR: ${errorMsg}`);
        vscode.window.showWarningMessage(errorMsg);
        return false;
    }

    log(`Spawning ${launch.host} Brain from: ${launch.exe} ${launch.args.join(' ')}`);
    try {
        const args = [...launch.args, ...brainScopeArgs(scope)];
        const windowEnv = {
            WB_HOST_PID: String(process.pid),
            WB_WORKSPACE_NAME: vscode.workspace.name ?? '',
            WB_WORKSPACE_ROOT: vscode.workspace.workspaceFolders?.[0]?.uri.fsPath ?? '',
        };
        if (launch.host === 'terminal') {
            openInTerminal(launch, args, windowEnv, log);
            return true;
        }
        const child = spawn(launch.exe, args, {
            detached: true,
            stdio: 'ignore',
            cwd: launch.cwd,
            env: buildBrainSpawnEnv(process.env, {
                ...windowEnv,
                ...resolveAutomationEnv(vscode.workspace.getConfiguration('wb'), log)
            })
        });

        child.on('error', (err) => {
            log(`Brain spawn error: ${err.message}`);
            if (brainProcess !== child) return; // a late event of an app that is gone must not wipe a newer one
            brainProcess = null;
            brainEverConnected = false;
        });

        child.on('exit', (code) => {
            log(`Brain process exited with code: ${code}`);
            if (brainProcess !== child) return;
            brainProcess = null;
            brainEverConnected = false;
        });

        child.unref();
        brainProcess = child;
        brainEverConnected = false;
        log(`Brain spawned successfully (PID: ${child.pid})`);
        return true;
    } catch (err: unknown) {
        const errMsg = err instanceof Error ? err.message : String(err);
        log(`Failed to spawn Brain: ${errMsg}`);
        brainProcess = null;
        return false;
    }
}

function openInTerminal(launch: BrainLaunch, args: string[], env: Record<string, string>, log: (msg: string) => void): void {
    const terminal = vscode.window.createTerminal({
        name: 'Contrepoint', shellPath: launch.exe, shellArgs: args, cwd: launch.cwd, env,
        // Not brought back by the next VS Code start: that would be an app nobody asked for.
        isTransient: true
    });
    keepTerminal(terminal, log);
    terminal.show();
}

function keepTerminal(terminal: vscode.Terminal, log: (msg: string) => void): void {
    const closed = vscode.window.onDidCloseTerminal((other) => {
        if (other !== terminal) return;
        closed.dispose();
        log(`The terminal closed with code: ${terminal.exitStatus?.code}`);
        if (brainTerminal !== terminal) return;
        brainTerminal = null;
        brainEverConnected = false;
    });
    brainTerminal = terminal;
    brainEverConnected = false;
}

function appLaunch(host: BrainHost, program: string): BrainLaunch {
    return { host, exe: program, args: host === 'godot' ? ['--', GODOT_BRAIN_ARG] : [], cwd: path.dirname(program) };
}
