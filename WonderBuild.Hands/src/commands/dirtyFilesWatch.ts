import * as vscode from 'vscode';
import { DirtyFilesPayload } from '../ipc/types';
import { dirtyFileDocuments } from './scmCommands';

/** Edits come in bursts: the set of unsaved files is compared once the editor has been quiet this long. */
export const DIRTY_FILES_DEBOUNCE_MS = 400;

/** The files with unsaved edits now, in a stable order (file documents only, as workspace/listDirtyFiles answers). */
function currentDirtyFiles(): string[] {
  return dirtyFileDocuments().map((d) => d.fileName).sort();
}

/**
 * Pushes `workspace/dirtyFilesChanged` when the set of files with unsaved edits changes: an edit, a save, a revert
 * (File: Revert File, undo back to the saved text), or a dirty file closed without saving. A revert writes nothing to
 * disk, so without this push the app's Architecture map would keep its "Unsaved" badge until something else refreshed
 * it. Debounced; nothing is sent while the set stays the same. `reset()` takes the current set as known (a Brain just
 * connected: it reads the unsaved files itself).
 */
export function watchDirtyFiles(
  send: (payload: DirtyFilesPayload) => void,
  debounceMs: number = DIRTY_FILES_DEBOUNCE_MS
): vscode.Disposable & { reset(): void } {
  let last = currentDirtyFiles().join('\n');
  let timer: ReturnType<typeof setTimeout> | undefined;

  const check = () => {
    timer = undefined;
    const files = currentDirtyFiles();
    const key = files.join('\n');
    if (key === last) return;
    last = key;
    send({ files });
  };
  const schedule = (document: vscode.TextDocument | undefined) => {
    if (document && document.uri?.scheme !== 'file') return;
    if (timer) clearTimeout(timer);
    timer = setTimeout(check, debounceMs);
  };

  const subscriptions = [
    // Also raised when only the dirty state changes (a save, a revert), with no content changes.
    vscode.workspace.onDidChangeTextDocument((e) => schedule(e.document)),
    vscode.workspace.onDidSaveTextDocument((document) => schedule(document)),
    vscode.workspace.onDidCloseTextDocument((document) => schedule(document))
  ];

  return {
    reset: () => {
      if (timer) clearTimeout(timer);
      timer = undefined;
      last = currentDirtyFiles().join('\n');
    },
    dispose: () => {
      if (timer) clearTimeout(timer);
      subscriptions.forEach((s) => s.dispose());
    }
  };
}
