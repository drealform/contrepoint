import * as vscode from 'vscode';
import * as os from 'os';
import * as path from 'path';

export const DEFAULT_PIPE_NAME = 'WonderBuildBridge';
const PIPE_NAME_PATTERN = /^[A-Za-z0-9._-]+$/;

/**
 * Which bridge this window serves:
 * - 'default': the shared WonderBuildBridge pipe and the default Brain profile.
 * - 'fallback': the default pipe was taken by another editor window, so this window serves its own pipe
 *   (WonderBuildBridge-<host>-<pid>) with the default profile; only a Brain launched from here connects to it.
 * - 'isolated': wb.pipeName with its own wb.brainProfileRoot, so a second Brain runs side by side (test windows).
 */
export type BrainScopeKind = 'default' | 'fallback' | 'isolated';

/** Per-window scope of the Brain bridge; process management is confined to it. */
export interface BrainScope {
  readonly kind: BrainScopeKind;
  readonly pipeName: string;
  readonly pipePath: string;
  readonly profileRoot: string | null;
  readonly isIsolated: boolean;
}

/**
 * Where a pipe of this name lives, as .NET's NamedPipeClientStream looks for it: a Windows named pipe, or on Linux and
 * macOS the Unix socket CoreFxPipe_<name> in the temp folder (TMPDIR, else /tmp, which a Brain launched from here inherits).
 */
export function pipePathFor(pipeName: string, platform: NodeJS.Platform = process.platform, tempDir: string = os.tmpdir()): string {
  return platform === 'win32' ? `\\\\.\\pipe\\${pipeName}` : path.posix.join(tempDir, `CoreFxPipe_${pipeName}`);
}

export function resolveBrainScope(): BrainScope {
  const config = vscode.workspace.getConfiguration('wb');
  const pipeName = config.get<string>('pipeName')?.trim() || DEFAULT_PIPE_NAME;
  const profileRoot = config.get<string>('brainProfileRoot')?.trim() || null;

  if (!PIPE_NAME_PATTERN.test(pipeName)) {
    throw new Error(`wb.pipeName '${pipeName}' is invalid: use letters, digits, '.', '_' or '-'.`);
  }
  if (profileRoot && !path.isAbsolute(profileRoot)) {
    throw new Error(`wb.brainProfileRoot '${profileRoot}' must be an absolute path.`);
  }

  const hasCustomPipe = pipeName !== DEFAULT_PIPE_NAME;
  if (hasCustomPipe !== (profileRoot !== null)) {
    throw new Error('wb.pipeName and wb.brainProfileRoot must be set together: a custom connection needs its own app profile and vice versa.');
  }

  return {
    kind: hasCustomPipe ? 'isolated' : 'default',
    pipeName,
    pipePath: pipePathFor(pipeName),
    profileRoot,
    isIsolated: hasCustomPipe
  };
}

/**
 * The scope a window serves when the default pipe is taken by another editor window: its own pipe, named after the
 * editor and this process, with the default Brain profile (the Brain's instance lock still allows one Brain per profile).
 */
export function fallbackBrainScope(hostKind: string, pid: number = process.pid): BrainScope {
  const safeHost = hostKind.replace(/[^A-Za-z0-9._-]/g, '') || 'editor';
  const pipeName = `${DEFAULT_PIPE_NAME}-${safeHost}-${pid}`;
  return { kind: 'fallback', pipeName, pipePath: pipePathFor(pipeName), profileRoot: null, isIsolated: false };
}

/**
 * Command-line switches that bind a spawned Brain to this scope. Passed as arguments (not environment)
 * so other windows can recognise scoped Brains by their command line.
 */
export function brainScopeArgs(scope: BrainScope): string[] {
  const args: string[] = [];
  if (scope.pipeName !== DEFAULT_PIPE_NAME) {
    args.push('--hands-pipe', scope.pipeName);
  }
  if (scope.profileRoot) {
    args.push('--profile-root', scope.profileRoot);
  }
  return args;
}

/**
 * PowerShell filter selecting Brain processes that belong to this scope:
 * - default: Brains with neither a profile root nor a pipe of their own (started from a default window, or by hand);
 * - fallback: only Brains started with this window's own pipe;
 * - isolated: only Brains started with its own profile root.
 */
export function buildScopeProcessFilter(scope: BrainScope): string {
  if (scope.profileRoot) {
    const escaped = scope.profileRoot.replace(/'/g, "''");
    return `($_.CommandLine -and $_.CommandLine.Contains('${escaped}'))`;
  }
  if (scope.kind === 'fallback') {
    // Pipe names hold only [A-Za-z0-9._-]; the name must end there, so ...-123 never matches ...-1234. The optional quote
    // is written \x22: the filter reaches powershell.exe as a command-line argument, where a literal " needs escaping.
    const pattern = `--hands-pipe\\s+\\x22?${scope.pipeName.replace(/\./g, '\\.')}\\x22?(\\s|$)`;
    return `($_.CommandLine -and $_.CommandLine -match '${pattern}')`;
  }
  return "-not ($_.CommandLine -and ($_.CommandLine.Contains('--profile-root') -or $_.CommandLine.Contains('--hands-pipe')))";
}
