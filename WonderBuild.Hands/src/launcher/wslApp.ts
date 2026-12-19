import * as path from 'path';
import { spawn } from 'child_process';
import { findInstalledProgram } from './appInstall';
import { findProgram } from './appRelease';

/** The Windows builds an editor downloads, best first: the cross-platform app, then the Windows app (WPF). */
const WINDOWS_BUILDS = ['app-godot-win-x64', 'app-wpf-small-win-x64', 'app-wpf-win-x64'];

/**
 * Inside WSL the app to start is the Windows one, downloaded by an editor on Windows into the shared folder
 * (%LOCALAPPDATA%\Contrepoint\app\<version>\<build>, seen from WSL under /mnt/c): the program of this extension's
 * version, or null when none is there.
 */
export function findWindowsApp(localAppData: string, version: string): string | null {
  const root = path.posix.join(localAppData, 'Contrepoint');
  return findInstalledProgram([root], version, WINDOWS_BUILDS,
    (folder) => findProgram(folder, 'godot', 'win-x64') ?? findProgram(folder, 'wpf', 'win-x64'));
}

/**
 * Starts the Windows app from WSL (interop runs the .exe); it finds this window through the discovery file. False when
 * it could not be started.
 */
export function startWindowsApp(program: string, log: (message: string) => void): boolean {
  try {
    const env = { ...process.env };
    delete env.ELECTRON_RUN_AS_NODE;
    const child = spawn(program, [], { detached: true, stdio: 'ignore', cwd: path.posix.dirname(program), env });
    child.on('error', (err) => log(`The Windows app could not start: ${err.message}`));
    child.unref();
    log(`Started the Windows app ${program}.`);
    return true;
  } catch (err) {
    log(`The Windows app could not start: ${String(err)}`);
    return false;
  }
}
