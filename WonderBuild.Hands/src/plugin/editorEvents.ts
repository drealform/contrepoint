import * as vscode from 'vscode';
import { findOpenFileDocument, normalizeFsPath } from '../utils/pathUtils';
import { QuietChanges, Throttle } from './quiet';

/** Sends one editor event to the app; dropped while no app has its session. */
export type Notify = (method: string, params: unknown) => void;

/** Command that saves the active editor and marks the armed change applied, whatever `wb.advanceOnSave` says. */
export const SAVE_AND_ADVANCE_COMMAND = 'wb.saveAndAdvance';

function isFile(document: vscode.TextDocument): boolean {
  return document.uri.scheme === 'file';
}

/**
 * VS Code's events as the editor protocol's notifications (docs/editor-protocol.md, Notifications): the active editor,
 * buffer changes (in full for the files the app watches, otherwise quietly), saves (with `advance` from Save and Mark
 * Change Applied, `automatic` when VS Code saved by itself), closes, and problems changes.
 */
export class EditorEvents implements vscode.Disposable {
  private readonly disposables: vscode.Disposable[] = [];
  private watched = new Set<string>();
  /** Documents whose next save says `advance` (Save and Mark Change Applied), until that save is seen or 5 s pass. */
  private readonly advanceNextSave = new Map<vscode.TextDocument, ReturnType<typeof setTimeout>>();
  /** Documents being saved by `files.autoSave`, not by the user: known only before the save, reported after it. */
  private readonly automaticSaves = new WeakSet<vscode.TextDocument>();
  private readonly quiet: QuietChanges;
  private readonly problems: Throttle;

  constructor(private readonly notify: Notify) {
    this.quiet = new QuietChanges(
      (filePath) => {
        const document = findOpenFileDocument(filePath);
        if (document) this.notify('editor/documentChanged', { filePath: document.uri.fsPath, version: document.version });
      },
      (filePath) => this.isWatched(filePath),
      normalizeFsPath);
    this.problems = new Throttle(() => this.notify('editor/problemsChanged', {}));
  }

  public register(): void {
    this.disposables.push(
      vscode.window.onDidChangeActiveTextEditor((editor) => {
        if (editor && isFile(editor.document)) {
          this.notify('editor/activeDocumentChanged', { filePath: editor.document.uri.fsPath, version: editor.document.version });
        }
      }),
      vscode.workspace.onDidChangeTextDocument((e) => this.onChanged(e)),
      vscode.workspace.onWillSaveTextDocument((e) => {
        if (e.reason === vscode.TextDocumentSaveReason.Manual) this.automaticSaves.delete(e.document);
        else this.automaticSaves.add(e.document);
      }),
      vscode.workspace.onDidSaveTextDocument((document) => {
        // Taken here, so a save that comes without the event above counts as the user's.
        const automatic = this.automaticSaves.delete(document);
        if (!isFile(document)) return;
        const advance = this.takeAdvance(document);
        this.notify('editor/documentSaved', {
          filePath: document.uri.fsPath,
          text: document.getText(),
          ...(advance ? { advance: true } : {}),
          ...(automatic ? { automatic: true } : {})
        });
      }),
      vscode.workspace.onDidCloseTextDocument((document) => {
        if (isFile(document)) this.notify('editor/documentClosed', { filePath: document.uri.fsPath });
      }),
      vscode.languages.onDidChangeDiagnostics(() => this.problems.trigger()),
      vscode.commands.registerCommand(SAVE_AND_ADVANCE_COMMAND, () => this.saveAndAdvance()),
      {
        dispose: () => {
          this.quiet.dispose();
          this.problems.dispose();
          for (const timer of this.advanceNextSave.values()) clearTimeout(timer);
          this.advanceNextSave.clear();
        }
      }
    );
  }

  /** `editor/watchDocuments`: the files whose changes go out in full from now on (replaces the set). */
  public watch(filePaths: readonly string[]): void {
    this.watched = new Set(filePaths.map((p) => normalizeFsPath(p)));
    for (const filePath of filePaths) this.quiet.drop(filePath);
  }

  public isWatched(filePath: string): boolean {
    return this.watched.has(normalizeFsPath(filePath));
  }

  /**
   * Saves the active editor, and the save says `advance`: the app marks the armed change applied when the file holds it,
   * whatever `wb.advanceOnSave` says (Ctrl+Alt+S).
   */
  public async saveAndAdvance(): Promise<void> {
    const document = vscode.window.activeTextEditor?.document;
    if (!document || !isFile(document)) return;
    if (!document.isDirty) {
      // Nothing to write, so no save event: the change may be in the file already (saved with Ctrl+S before).
      this.notify('editor/documentSaved', { filePath: document.uri.fsPath, text: document.getText(), advance: true });
      return;
    }
    // The save event may arrive after save() resolves: the mark waits for it a while.
    this.takeAdvance(document);
    this.advanceNextSave.set(document, setTimeout(() => this.advanceNextSave.delete(document), 5000));
    try {
      if (!(await document.save())) this.takeAdvance(document);
    } catch (err) {
      this.takeAdvance(document);
      throw err;
    }
  }

  private takeAdvance(document: vscode.TextDocument): boolean {
    const timer = this.advanceNextSave.get(document);
    if (timer === undefined) return false;
    clearTimeout(timer);
    this.advanceNextSave.delete(document);
    return true;
  }

  public dispose(): void {
    for (const d of this.disposables.splice(0)) d.dispose();
  }

  private onChanged(e: vscode.TextDocumentChangeEvent): void {
    const document = e.document;
    if (!isFile(document) || e.contentChanges.length === 0) return;
    const filePath = document.uri.fsPath;
    if (!this.isWatched(filePath)) {
      this.quiet.changed(filePath);
      return;
    }
    // In full, at once and in order: the app follows an armed change through these. Ranges are in the text before
    // the change, as VS Code gives them.
    this.notify('editor/documentChanged', {
      filePath,
      version: document.version,
      edits: e.contentChanges.map((c) => ({
        range: { start: { line: c.range.start.line, character: c.range.start.character }, end: { line: c.range.end.line, character: c.range.end.character } },
        text: c.text
      })),
      text: document.getText()
    });
  }
}
