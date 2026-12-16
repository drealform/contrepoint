import * as vscode from 'vscode';
import * as fs from 'fs';
import * as path from 'path';
import { ChildProcess, spawn } from 'child_process';
import { logger } from '../core/logger';

/**
 * GNOME on Wayland lets no app raise VS Code, and VS Code takes no activation token. When VS Code runs through
 * XWayland (started with --ozone-platform=x11), its own command line does bring the window forward: `code -r` opens
 * the workspace in this window and focuses it. With `wb.raiseWithCommandLine` on, the extension raises its window that
 * way when the app asks. In native Wayland mode the same command makes GNOME show "Visual Studio Code is ready"
 * instead, so it is never run there.
 */
export function raiseWithCommandLineEnabled(): boolean {
  return vscode.workspace.getConfiguration('wb').get<boolean>('raiseWithCommandLine', false) === true;
}

/** Reads /proc: a process's command line, and its parent from its stat line. */
export interface ProcReader {
  cmdline(pid: number): string[] | null;
  parent(pid: number): number | null;
  /** Every pid in /proc, for the search when the parent chain breaks. */
  pids(): number[];
  /** The program a process runs (/proc/<pid>/exe), or null when it cannot be read. */
  exe(pid: number): string | null;
}

export const realProc: ProcReader = {
  cmdline: (pid) => {
    try {
      return fs.readFileSync(`/proc/${pid}/cmdline`, 'utf8').split('\0').filter((a) => a.length > 0);
    } catch {
      return null;
    }
  },
  parent: (pid) => {
    try {
      const stat = fs.readFileSync(`/proc/${pid}/stat`, 'utf8');
      const ppid = Number(stat.slice(stat.lastIndexOf(')') + 2).split(' ')[1]);
      return Number.isInteger(ppid) ? ppid : null;
    } catch {
      return null;
    }
  },
  pids: () => {
    try {
      return fs.readdirSync('/proc').filter((n) => /^\d+$/.test(n)).map(Number);
    } catch {
      return [];
    }
  },
  exe: (pid) => {
    try {
      return fs.realpathSync(`/proc/${pid}/exe`);
    } catch {
      return null;
    }
  }
};

const isHelper = (args: readonly string[]) => args.some((a) => a.startsWith('--type='));

/**
 * The command lines that may be VS Code's main process: the first ancestor of the extension host started without
 * --type= (renderers, zygotes, utility processes and the extension host have one), alone. Electron starts the extension
 * host through its zygote helpers, so the chain can be long, and a separate process namespace can break it: then every
 * process running this same program without --type= is a candidate, since /proc no longer says which one is this
 * window's. Empty when none is found.
 */
export function readMainProcesses(proc: ProcReader = realProc, startPid: number = process.ppid, program: string | null = safeExecPath()): string[][] {
  let pid: number | null = startPid;
  for (let depth = 0; depth < 12 && pid !== null && pid > 1; depth++) {
    const args = proc.cmdline(pid);
    if (args === null) break;
    if (args.length > 0 && !isHelper(args)) return [args];
    pid = proc.parent(pid);
  }
  if (!program) return [];
  return proc.pids()
    .filter((p) => proc.exe(p) === program)
    .map((p) => proc.cmdline(p))
    .filter((args): args is string[] => args !== null && args.length > 0 && !isHelper(args));
}

/** The --user-data-dir a main process runs with (either spelling), or undefined for VS Code's default one. */
function userDataDirOf(args: readonly string[]): string | undefined {
  for (let i = 0; i < args.length; i++) {
    if (args[i].startsWith('--user-data-dir=')) return args[i].slice('--user-data-dir='.length);
    if (args[i] === '--user-data-dir' && i + 1 < args.length) return args[i + 1];
  }
  return undefined;
}

/**
 * The --user-data-dir that reaches this window's VS Code: undefined for the default one, null when the candidates
 * differ (or there are none). Two instances agreeing they run on X11 is enough to know this window does, but not to know
 * which instance `code -r` should talk to: the wrong one would open the workspace in a window of its own.
 */
export function sharedUserDataDir(mains: readonly (readonly string[])[]): string | undefined | null {
  if (mains.length === 0) return null;
  const dirs = new Set(mains.map(userDataDirOf));
  return dirs.size === 1 ? [...dirs][0] : null;
}

/** A file workspace or folder as `vscode.workspace` gives it, reduced to what {@link raiseTarget} reads. */
interface WorkspaceUri { readonly scheme: string; readonly fsPath: string }

/**
 * What `code -r` can address as this whole window: its saved .code-workspace file, or its one folder. Null for an
 * untitled multi-root workspace (VS Code would open its first folder on its own, in the last active window, replacing
 * that window's workspace), an empty window, or a workspace not on disk.
 */
export function raiseTarget(workspaceFile: WorkspaceUri | undefined, folders: readonly { readonly uri: WorkspaceUri }[] | undefined): string | null {
  if (workspaceFile) return workspaceFile.scheme === 'file' ? workspaceFile.fsPath : null;
  return folders?.length === 1 && folders[0].uri.scheme === 'file' ? folders[0].uri.fsPath : null;
}

const windowRaiseTarget = () => raiseTarget(vscode.workspace.workspaceFile, vscode.workspace.workspaceFolders);

/** The app's wait when it names none (versions before deadlineMs): 2 s with a token, 5 s without; this fits the longer. */
export const DEFAULT_CLI_TIMEOUT_MS = 4000;
/** Left of the app's deadline for the answer to travel back before the app gives up and steps aside. */
const ANSWER_MARGIN_MS = 500;
/** Below this `code -r` rarely finishes (it starts a Node process), so the raise is not tried at all. */
export const MIN_CLI_TIMEOUT_MS = 1000;
/** Never longer than this, whatever deadline the app names. */
const MAX_CLI_TIMEOUT_MS = 10000;

/**
 * How long `code -r` may run so it ends before the app stops waiting (deadlineMs, from the app's request), or null
 * when that leaves too little time to try. A raise that VS Code's main process already received cannot be taken back
 * by ending the command, so the command must end first: a raise after the app stepped aside would take the focus
 * from whatever the user went to next.
 */
export function cliTimeoutFor(deadlineMs: number | undefined): number | null {
  const timeout = deadlineMs === undefined ? DEFAULT_CLI_TIMEOUT_MS : deadlineMs - ANSWER_MARGIN_MS;
  return timeout >= MIN_CLI_TIMEOUT_MS ? Math.min(timeout, MAX_CLI_TIMEOUT_MS) : null;
}

function safeExecPath(): string | null {
  try {
    return fs.realpathSync(process.execPath);
  } catch {
    return null;
  }
}

/** True when VS Code draws through XWayland: --ozone-platform=x11 (or the hint) on its command line, or in its environment. */
export function runsOnX11(mainArgs: readonly string[] | null, env: NodeJS.ProcessEnv = process.env): boolean {
  const x11 = (v: string | undefined) => (v ?? '').trim().toLowerCase() === 'x11';
  if (mainArgs) {
    for (let i = 0; i < mainArgs.length; i++) {
      const a = mainArgs[i];
      const m = /^--ozone-platform(?:-hint)?=(.*)$/.exec(a);
      if (m) return x11(m[1]);
      if ((a === '--ozone-platform' || a === '--ozone-platform-hint') && i + 1 < mainArgs.length) return x11(mainArgs[i + 1]);
    }
  }
  return x11(env.ELECTRON_OZONE_PLATFORM_HINT);
}

/** The `code` command of this VS Code: bin/<applicationName> beside its resources. */
function cliPath(): string | null {
  try {
    const product = JSON.parse(fs.readFileSync(path.join(vscode.env.appRoot, 'product.json'), 'utf8'));
    const name = typeof product.applicationName === 'string' ? product.applicationName : 'code';
    const cli = path.resolve(vscode.env.appRoot, '..', '..', 'bin', name);
    return fs.existsSync(cli) ? cli : null;
  } catch {
    return null;
  }
}

/** Why this window cannot raise itself with its command line now, or null when it can. */
export function whyNotRaiseWithCommandLine(): string | null {
  if (process.platform !== 'linux') return 'not Linux';
  if (vscode.env.remoteName) return 'a remote window';
  if (!raiseWithCommandLineEnabled()) return 'wb.raiseWithCommandLine is off';
  if (!windowRaiseTarget()) return 'code -r cannot address this window as a whole (an untitled multi-root workspace or no folder; save the workspace to a file)';
  const mains = readMainProcesses();
  if (mains.length === 0) return "VS Code's main process was not found in /proc";
  const x11 = mains.filter((args) => runsOnX11(args)).length;
  if (x11 === 0) return 'VS Code runs on native Wayland (no --ozone-platform=x11)';
  if (x11 < mains.length) return 'several VS Code instances run, not all through XWayland, and /proc does not say which is this window\'s';
  if (sharedUserDataDir(mains) === null) return 'several VS Code instances run with different --user-data-dir, and /proc does not say which is this window\'s';
  if (!cliPath()) return `the code command was not found beside VS Code (${vscode.env.appRoot})`;
  return null;
}

export function canRaiseWithCommandLine(): boolean {
  return whyNotRaiseWithCommandLine() === null;
}

/**
 * Raises this window with `code -r <workspace>`: the workspace is open here, so the command only focuses the window
 * (open editors and the armed selection stay as they are). A VS Code started with its own --user-data-dir is reached
 * through the same one. deadlineMs is how long the app waits for the answer (see {@link cliTimeoutFor}).
 */
export async function raiseWithCommandLine(deadlineMs?: number): Promise<boolean> {
  const cli = cliPath();
  const target = windowRaiseTarget();
  if (!cli || !target) return false;
  const timeout = cliTimeoutFor(deadlineMs);
  if (timeout === null) {
    logger.info('editorFocus', `No command-line raise: the app waits ${deadlineMs} ms, too short for '${path.basename(cli)} -r'.`);
    return false;
  }
  // Read again: an instance may have started or ended since the capability check.
  const userDataDir = sharedUserDataDir(readMainProcesses());
  if (userDataDir === null) {
    logger.info('editorFocus', 'No command-line raise: several VS Code instances run with different --user-data-dir.');
    return false;
  }
  const args = [...(userDataDir !== undefined ? [`--user-data-dir=${userDataDir}`] : []), '-r', target];
  const failure = await runWithGroupTimeout(cli, args, timeout);
  if (failure) logger.warn('editorFocus', `Raising the window with '${path.basename(cli)} -r' failed: ${failure}`);
  else logger.info('editorFocus', `Raised the window with '${path.basename(cli)} -r' (VS Code runs through XWayland).`);
  return failure === null;
}

/** What {@link runWithGroupTimeout} starts and ends a process with (replaced in tests). */
export interface GroupProcessRunner {
  spawn(file: string, args: readonly string[], detached: boolean): ChildProcess;
  killGroup(pid: number): void;
}

const realRunner: GroupProcessRunner = {
  spawn: (file, args, detached) => spawn(file, args, { detached, stdio: ['ignore', 'ignore', 'pipe'] }),
  killGroup: (pid) => process.kill(-pid, 'SIGKILL')
};

/**
 * Runs the command and waits at most `timeoutMs`; null when it exited 0, else why not. On Linux and macOS `code` is a
 * shell script whose Electron CLI child does the raise, so the command runs in its own process group and the timeout
 * ends the whole group: ending only the script would leave the child to raise the window after the app stepped aside.
 */
export function runWithGroupTimeout(
  file: string,
  args: readonly string[],
  timeoutMs: number,
  runner: GroupProcessRunner = realRunner,
  platform: NodeJS.Platform = process.platform
): Promise<string | null> {
  const group = platform !== 'win32';
  return new Promise<string | null>((resolve) => {
    let settled = false;
    const settle = (failure: string | null) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      resolve(failure);
    };
    let child: ChildProcess;
    try {
      child = runner.spawn(file, args, group);
    } catch (err: unknown) {
      resolve(err instanceof Error ? err.message : String(err));
      return;
    }
    let stderr = '';
    child.stderr?.on('data', (chunk: Buffer | string) => { if (stderr.length < 2000) stderr += chunk.toString(); });
    const timer = setTimeout(() => {
      try {
        // pid > 0: process.kill(-0) would end this process's own group.
        if (group && child.pid !== undefined && child.pid > 0) runner.killGroup(child.pid);
        else child.kill('SIGKILL');
      } catch (err: unknown) {
        logger.warn('editorFocus', `Ending the timed-out command failed: ${err instanceof Error ? err.message : String(err)}`);
      }
      settle(`timed out after ${timeoutMs} ms`);
    }, timeoutMs);
    child.on('error', (err) => settle(err.message));
    child.on('exit', (code, signal) => settle(code === 0 ? null : `exited with ${code !== null ? `code ${code}` : signal}${stderr.trim() ? `: ${stderr.trim()}` : ''}`));
  });
}
