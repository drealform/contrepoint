import * as vscode from 'vscode';
import * as fs from 'fs';
import * as path from 'path';
import { execFile } from 'child_process';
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
 * The command line of VS Code's main process: the first ancestor of the extension host started without --type=
 * (renderers, zygotes, utility processes and the extension host have one). Electron starts the extension host through
 * its zygote helpers, so the chain can be long, and a separate process namespace can break it: then the main process
 * is the one running this same program without --type=, if exactly one does (or all such agree on the platform flag).
 */
export function readMainProcessArgs(proc: ProcReader = realProc, startPid: number = process.ppid, program: string | null = safeExecPath()): string[] | null {
  let pid: number | null = startPid;
  for (let depth = 0; depth < 12 && pid !== null && pid > 1; depth++) {
    const args = proc.cmdline(pid);
    if (args === null) break;
    if (args.length > 0 && !isHelper(args)) return args;
    pid = proc.parent(pid);
  }
  if (!program) return null;
  const mains = proc.pids()
    .filter((p) => proc.exe(p) === program)
    .map((p) => proc.cmdline(p))
    .filter((args): args is string[] => args !== null && args.length > 0 && !isHelper(args));
  if (mains.length === 0) return null;
  const x11 = mains.map((args) => runsOnX11(args, {}));
  return x11.every((v) => v === x11[0]) ? mains[0] : null;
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
  const mainArgs = readMainProcessArgs();
  if (!mainArgs) return "VS Code's main process was not found in /proc";
  if (!runsOnX11(mainArgs)) return 'VS Code runs on native Wayland (no --ozone-platform=x11)';
  if (!cliPath()) return `the code command was not found beside VS Code (${vscode.env.appRoot})`;
  return null;
}

export function canRaiseWithCommandLine(): boolean {
  return whyNotRaiseWithCommandLine() === null;
}

/**
 * Raises this window with `code -r <workspace>`: the workspace is open here, so the command only focuses the window
 * (open editors and the armed selection stay as they are). A VS Code started with its own --user-data-dir is reached
 * through the same one.
 */
export async function raiseWithCommandLine(): Promise<boolean> {
  const cli = cliPath();
  const target = vscode.workspace.workspaceFile?.scheme === 'file'
    ? vscode.workspace.workspaceFile.fsPath
    : vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
  if (!cli || !target) return false;
  const userDataDir = readMainProcessArgs()?.find((a) => a.startsWith('--user-data-dir='));
  const args = [...(userDataDir ? [userDataDir] : []), '-r', target];
  return await new Promise<boolean>((resolve) => {
    execFile(cli, args, { timeout: 10000 }, (error) => {
      if (error) logger.warn('editorFocus', `Raising the window with '${path.basename(cli)} -r' failed: ${error.message}`);
      else logger.info('editorFocus', `Raised the window with '${path.basename(cli)} -r' (VS Code runs through XWayland).`);
      resolve(!error);
    });
  });
}
