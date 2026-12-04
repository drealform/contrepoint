import * as fs from 'fs';
import * as path from 'path';
import * as vscode from 'vscode';
import { logger } from './core/logger';

/** workspaceState key: the user chose not to be told again that a harness file stands in for CONTREPOINT.md. */
export const HARNESS_NOTICE_DISMISSED_KEY = 'wb.harnessKnowledgeNoticeDismissed';

const CREATE = 'Create CONTREPOINT.md';
const DISMISS = "Don't show again";

// The knowledge files are read every turn; the notice is shown at most once per VS Code session.
let shownThisSession = false;

/** Lets a test start a new session. */
export function resetHarnessKnowledgeNotice(): void {
  shownThisSession = false;
}

/**
 * Tells the user that an agent harness's instruction file (CLAUDE.md, GEMINI.md) is the workspace knowledge, and
 * offers to copy it to CONTREPOINT.md to tune. Once that file exists the harness file is no longer read.
 */
export async function showHarnessKnowledgeNotice(fileName: string, rootPath: string, state: vscode.Memento): Promise<void> {
  if (shownThisSession || state.get<boolean>(HARNESS_NOTICE_DISMISSED_KEY, false)) return;
  shownThisSession = true;

  const choice = await vscode.window.showWarningMessage(
    `Contrepoint is using ${fileName} as workspace knowledge. It was written for an agent harness, and Contrepoint ` +
      'uses only its code conventions. Tune the rules in a CONTREPOINT.md.',
    CREATE,
    DISMISS);

  if (choice === DISMISS) {
    await state.update(HARNESS_NOTICE_DISMISSED_KEY, true);
    return;
  }
  if (choice !== CREATE) return;

  const target = path.join(rootPath, 'CONTREPOINT.md');
  try {
    // 'wx' never overwrites: a CONTREPOINT.md made meanwhile is opened as it is.
    fs.writeFileSync(target, fs.readFileSync(path.join(rootPath, fileName)), { flag: 'wx' });
  } catch (err: unknown) {
    if ((err as NodeJS.ErrnoException).code !== 'EEXIST') {
      const msg = err instanceof Error ? err.message : String(err);
      logger.error('harnessKnowledgeNotice', `[Knowledge] Could not create '${target}': ${msg}`);
      return;
    }
  }
  await vscode.window.showTextDocument(vscode.Uri.file(target));
}
