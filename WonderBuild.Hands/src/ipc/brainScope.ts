import * as vscode from 'vscode';
import * as path from 'path';
import { editorPipeName, editorPipePath, pipeTokenFile } from '../plugin/editorPipe';

export const DEFAULT_PIPE_NAME = 'WonderBuildBridge';
const PIPE_NAME_PATTERN = /^[A-Za-z0-9._-]+$/;

/**
 * Which app this window works with:
 * - 'default': the app of the default profile, on its editor pipe ContrepointEditor.
 * - 'isolated': wb.pipeName with its own wb.brainProfileRoot, so a second app runs side by side (test windows); the app
 *   is started with --hands-pipe <pipeName> --profile-root <root> and serves the editor pipe <pipeName>.editor.
 */
export type BrainScopeKind = 'default' | 'isolated';

/** Per-window scope of the app; process management is confined to it. */
export interface BrainScope {
  readonly kind: BrainScopeKind;
  /** The Hands pipe name the app is started with (only an isolated one is passed). */
  readonly pipeName: string;
  /** The editor pipe the app serves for this scope (EditorProtocol.PipeName), and where it lives. */
  readonly editorPipeName: string;
  readonly editorPipePath: string;
  /** Windows: where the app keeps the editor pipe's token (null elsewhere). */
  readonly editorPipeTokenFile: string | null;
  readonly profileRoot: string | null;
  readonly isIsolated: boolean;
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
    editorPipeName: editorPipeName(hasCustomPipe ? pipeName : null),
    editorPipePath: editorPipePath(editorPipeName(hasCustomPipe ? pipeName : null)),
    editorPipeTokenFile: pipeTokenFile(editorPipeName(hasCustomPipe ? pipeName : null), profileRoot),
    profileRoot,
    isIsolated: hasCustomPipe
  };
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
