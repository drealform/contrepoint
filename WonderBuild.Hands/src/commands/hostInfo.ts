import * as vscode from 'vscode';

/** The Hands protocol revision (HandsProtocol.Version in the app), for the stale-app check. */
export const HANDS_PROTOCOL_VERSION = 1;

const HANDS_EXTENSION_ID = 'drealform.contrepoint';

/** This extension's version ('' when VS Code does not know the extension, e.g. a test host). */
export function handsVersion(): string {
  return vscode.extensions.getExtension(HANDS_EXTENSION_ID)?.packageJSON?.version ?? '';
}

/** The editor family from VS Code's application name; the forks report their own name there. */
export function hostKindOf(appName: string): string {
  const name = appName.toLowerCase();
  if (name.includes('cursor')) return 'cursor';
  if (name.includes('windsurf')) return 'windsurf';
  if (name.includes('vscodium')) return 'vscodium';
  return 'vscode';
}
