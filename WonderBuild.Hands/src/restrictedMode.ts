import * as vscode from 'vscode';

/** What the trusted-folder gate needs from VS Code (injected so tests can drive it). */
export interface TrustApi {
  isTrusted(): boolean;
  onDidGrantTrust(listener: () => void): vscode.Disposable;
  registerCommand(id: string, run: () => unknown): vscode.Disposable;
  showWarning(message: string, ...actions: string[]): Thenable<string | undefined>;
  manageTrust(): void;
}

export const RESTRICTED_MESSAGE =
  'Contrepoint edits files and starts its app, so it works only in a trusted folder. Trust this folder to use it.';
export const MANAGE_TRUST = 'Manage Workspace Trust';

export const vscodeTrustApi: TrustApi = {
  isTrusted: () => vscode.workspace.isTrusted,
  onDidGrantTrust: (listener) => vscode.workspace.onDidGrantWorkspaceTrust(listener),
  registerCommand: (id, run) => vscode.commands.registerCommand(id, run),
  showWarning: (message, ...actions) => vscode.window.showWarningMessage(message, ...actions),
  manageTrust: () => void vscode.commands.executeCommand('workbench.trust.manage')
};

/**
 * Runs `start` now in a trusted folder. In Restricted Mode it registers only placeholders for the extension's commands,
 * which say why nothing happens and offer to manage trust; when the folder is trusted, the placeholders go first (so
 * the real commands can register under the same names) and `start` runs, without a reload.
 */
export function startWhenTrusted(
  commandIds: readonly string[],
  subscriptions: { push(...items: vscode.Disposable[]): unknown },
  start: () => void,
  api: TrustApi = vscodeTrustApi
): void {
  if (api.isTrusted()) {
    start();
    return;
  }
  const explain = async () => {
    if (await api.showWarning(RESTRICTED_MESSAGE, MANAGE_TRUST) === MANAGE_TRUST) api.manageTrust();
  };
  const placeholders = commandIds.map((id) => api.registerCommand(id, explain));
  let started = false;
  const granted = api.onDidGrantTrust(() => {
    if (started) return;
    started = true;
    for (const p of placeholders) p.dispose();
    granted.dispose();
    start();
  });
  subscriptions.push(granted, ...placeholders);
}

/** The command ids the extension contributes, from its package.json. */
export function contributedCommandIds(packageJson: unknown): string[] {
  const commands = (packageJson as { contributes?: { commands?: { command?: unknown }[] } })?.contributes?.commands ?? [];
  return commands.map((c) => c.command).filter((c): c is string => typeof c === 'string');
}
