import * as vscode from 'vscode';
import { logger } from '../core/logger';
import { canRaiseWithCommandLine, raiseWithCommandLine, whyNotRaiseWithCommandLine } from '../commands/raiseWithCli';

const activateWindowCommand = 'workbench.action.activateWindowWithToken';

/** Whether VS Code itself takes an activation token (no release does yet). */
async function supportsTokenActivation(): Promise<boolean> {
  try {
    return await vscode.commands.executeCommand<boolean>(activateWindowCommand) === true;
  } catch {
    return false;
  }
}

/**
 * Capability `windowActivation`: on Linux only, outside test windows and remote windows, when VS Code takes the app's
 * activation token or may raise itself with its own command line (wb.raiseWithCommandLine under XWayland).
 */
export async function supportsWindowActivation(automationWindow: boolean): Promise<boolean> {
  if (process.platform !== 'linux' || automationWindow || vscode.env.remoteName) return false;
  if (await supportsTokenActivation()) return true;
  const whyNot = whyNotRaiseWithCommandLine();
  if (whyNot === null) {
    logger.info('editorFocus', 'VS Code runs through XWayland and wb.raiseWithCommandLine is on: the window is raised with its command line.');
    return true;
  }
  logger.info('editorFocus', `The editor did not advertise Wayland activation support; no command-line raise: ${whyNot}.`);
  return false;
}

/** A token the app may hand on: one line of at most 1024 characters; anything else is left out. */
export function validToken(token: unknown): string | undefined {
  return typeof token === 'string' && token.length > 0 && token.length <= 1024 && !/[\x00-\x1f\x7f]/.test(token) ? token : undefined;
}

/**
 * `editor/reveal`: raises this window with the app's activation token, or without it where the system allows (`code -r`
 * under XWayland). False when it could not, and everywhere but Linux, where the app raises the window by its process.
 */
export async function revealWindow(params: any, automationWindow: boolean): Promise<boolean> {
  if (process.platform !== 'linux' || automationWindow || vscode.env.remoteName) return false;
  const token = validToken(params?.activationToken);
  const deadline: unknown = params?.deadlineMs;
  const deadlineMs = typeof deadline === 'number' && Number.isInteger(deadline) && deadline > 0 && deadline <= 60000 ? deadline : undefined;
  if (token !== undefined && await supportsTokenActivation()) {
    return await vscode.commands.executeCommand<boolean>(activateWindowCommand, token) === true;
  }
  // The token is the app's proof of the user's click; `code -r` needs none (XWayland grants it), so it goes unused.
  return canRaiseWithCommandLine() ? await raiseWithCommandLine(deadlineMs) : false;
}
