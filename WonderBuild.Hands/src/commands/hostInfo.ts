import * as vscode from 'vscode';
import { HostInfoPayload, HostInfoRequest } from '../ipc/types';

/** The Hands protocol revision (HandsProtocol.Version in the Brain): 1 added host/getInfo. */
export const HANDS_PROTOCOL_VERSION = 1;

const HANDS_EXTENSION_ID = 'drealform.contrepoint';

/** This extension's version ('' when VS Code does not know the extension, e.g. a test host). */
export function handsVersion(): string {
  return vscode.extensions.getExtension(HANDS_EXTENSION_ID)?.packageJSON?.version ?? '';
}

let appDescribed: ((app: HostInfoRequest | null) => void) | null = null;

/** Hears what the app says about itself in each host/getInfo (null from an app that sends nothing). */
export function onAppDescribed(listener: ((app: HostInfoRequest | null) => void) | null): void {
  appDescribed = listener;
}

/** The app's host/getInfo parameters, when they are an object; an older app sends none. */
export function readAppDescription(params: unknown): HostInfoRequest | null {
  return params !== null && typeof params === 'object' && !Array.isArray(params) ? params as HostInfoRequest : null;
}

/** The editor family from VS Code's application name; the forks report their own name there. */
export function hostKindOf(appName: string): string {
  const name = appName.toLowerCase();
  if (name.includes('cursor')) return 'cursor';
  if (name.includes('windsurf')) return 'windsurf';
  if (name.includes('vscodium')) return 'vscodium';
  return 'vscode';
}

/**
 * Answers host/getInfo: which editor this is and what it can do. Every VS Code-based editor offers the same features;
 * window reload is only accepted in automation windows (see createConfiguredRouter).
 */
export function handleGetHostInfo(windowReload: boolean, params?: unknown): HostInfoPayload {
  try {
    appDescribed?.(readAppDescription(params));
  } catch {
    // The answer must go out whatever the listener does.
  }
  const appName = vscode.env?.appName || 'Visual Studio Code';
  return {
    hostKind: hostKindOf(appName),
    hostName: appName,
    hostVersion: vscode.version ?? '',
    handsVersion: handsVersion(),
    protocolVersion: HANDS_PROTOCOL_VERSION,
    pid: process.pid,
    workspaceName: vscode.workspace.name ?? null,
    workspaceRoots: (vscode.workspace.workspaceFolders ?? []).map((f) => f.uri.fsPath),
    capabilities: {
      decorations: true,
      diffView: true,
      reliableSaveSignal: true,
      problemsPush: true,
      diagnosticsForUnopenedFiles: true,
      windowReload,
      clipboardPaste: true
    }
  };
}
