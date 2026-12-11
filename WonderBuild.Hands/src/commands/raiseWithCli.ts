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

/** The command line of VS Code's main process: the extension host's parent, or an ancestor a few levels up. */
export function readMainProcessArgs(
  readFile: (p: string) => string = (p) => fs.readFileSync(p, 'utf8'),
  startPid: number = process.ppid
): string[] | null {
  let pid = startPid;
  for (let depth = 0; depth < 4 && pid > 1; depth++) {
    let args: string[];
    try {
      args = readFile(`/proc/${pid}/cmdline`).split('\0').filter((a) => a.length > 0);
    } catch {
      return null;
    }
    // The main process is the one started without --type= (renderers, utility processes and the extension host have one).
    if (args.length > 0 && !args.some((a) => a.startsWith('--type='))) return args;
    try {
      const stat = readFile(`/proc/${pid}/stat`);
      const fields = stat.slice(stat.lastIndexOf(')') + 2).split(' ');
      pid = Number(fields[1]);
    } catch {
      return null;
    }
  }
  return null;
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

/** Whether this window can raise itself with its command line now: the setting is on and VS Code runs through XWayland. */
export function canRaiseWithCommandLine(): boolean {
  return process.platform === 'linux' && !vscode.env.remoteName && raiseWithCommandLineEnabled() &&
    runsOnX11(readMainProcessArgs()) && cliPath() !== null;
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
