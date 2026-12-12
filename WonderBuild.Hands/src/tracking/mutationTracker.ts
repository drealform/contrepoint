import * as vscode from 'vscode';
import { LocateMutationPayload, MutationStatusEventPayload, MutationDisarmedEventPayload } from '../ipc/types';
import { ArmedTarget, MutationStateMachine } from './mutationStateMachine';
import { EditorDocumentBridge } from './editorDocumentBridge';
import { logger } from '../core/logger';
import { traitsOf } from '../core/mutationActions';
import { findOpenFileDocument } from '../utils/pathUtils';

export { ArmedTarget };

export class MutationTracker {
  private readonly stateMachine = new MutationStateMachine();
  private bridge: EditorDocumentBridge | null = null;
  private readonly deferClipboard = process.platform === 'linux' &&
    (process.env.XDG_SESSION_TYPE === 'wayland' || Boolean(process.env.WAYLAND_DISPLAY));
  private pendingClipboard: ArmedTarget | null = null;
  // Set by initialize: a release Hands decides on its own is told to the Brain, and the highlights go.
  private disarmEmitter: ((payload: MutationDisarmedEventPayload) => void) | null = null;
  private clearDecorations: (() => void) | null = null;

  /**
   * clearDecorations removes the armed-change highlights (passed in, so this module does not import the commands
   * that import it).
   */
  public initialize(
    context: vscode.ExtensionContext,
    statusEmitter: (payload: MutationStatusEventPayload) => void,
    disarmEmitter?: (payload: MutationDisarmedEventPayload) => void,
    clearDecorations?: () => void
  ): void {
    this.stateMachine.setEmitter(statusEmitter);
    this.bridge = new EditorDocumentBridge(this.stateMachine);
    this.disarmEmitter = disarmEmitter ?? null;
    this.clearDecorations = clearDecorations ?? null;
    // INVARIANT: a change Hands releases on its own (its file closed, its anchor edited away) keeps no highlight: the
    // Brain is only told about the release and sends no clear for it.
    this.bridge.setDisarmEmitter(payload => {
      this.clearDecorations?.();
      disarmEmitter?.(payload);
    });
    this.bridge.register(context);
    if (this.deferClipboard) {
      context.subscriptions.push(vscode.window.onDidChangeWindowState(state => {
        if (state.focused) void this.flushClipboard();
      }));
    }
  }

  public async copyArmedText(): Promise<void> {
    const target = this.currentTarget;
    if (!target) throw new Error('Cannot copy the text of an unarmed change.');
    // Wayland can ignore clipboard writes from a window that hasn't received focus yet.
    if (this.deferClipboard && !vscode.window.state.focused) {
      this.pendingClipboard = target;
      return;
    }
    try {
      await vscode.env.clipboard.writeText(target.expectedPayload);
    } catch (error) {
      if (target === this.currentTarget) this.disarm(target.mutationId, target.armSessionToken);
      throw error;
    }
  }

  private async flushClipboard(): Promise<void> {
    const target = this.pendingClipboard;
    this.pendingClipboard = null;
    if (!target || target !== this.currentTarget) return;

    try {
      await vscode.env.clipboard.writeText(target.expectedPayload);
    } catch (error) {
      logger.error('MutationTracker', `Could not copy armed change ${target.mutationId}: ${String(error)}`);
      // Release the change like an immediate copy failure does: its clipboard holds stale text, so pasting would apply
      // the wrong code. Unlike that failure no command is waiting for an answer, so the Brain is told here, or it would
      // stay Armed while Hands no longer tracks the change.
      // A change replaced while the copy ran is not the user's any more: no release, and no message about it.
      if (target === this.currentTarget && this.disarm(target.mutationId, target.armSessionToken)) {
        this.clearDecorations?.();
        this.disarmEmitter?.({ mutationId: target.mutationId, armSessionToken: target.armSessionToken ?? undefined, reason: 'ClipboardFailed' });
        void vscode.window.showErrorMessage('Contrepoint could not copy the armed change to the clipboard. Use Locate to try again.');
      }
    }
  }

  /** targetRange: the code the change replaces; only an edit touching it counts as the change. */
  public arm(target: ArmedTarget, targetRange?: vscode.Range): void {
    this.pendingClipboard = null;
    this.bridge?.resetPastedRange();
    // An in-file deletion keeps the code it removes, so only its real removal counts (see setArmedRange).
    const deletionDocument = targetRange && traitsOf(target.action).isDelete ? findOpenFileDocument(target.filePath) : undefined;
    this.bridge?.setArmedRange(targetRange ?? null, deletionDocument);
    this.stateMachine.arm(target);
  }

  public armFromPayload(
    payload: LocateMutationPayload,
    documentUriOrPath: vscode.Uri | string,
    expectedPayload: string = '',
    nextBaselineText?: string,
    targetRange?: vscode.Range
  ): void {
    const fsPath = typeof documentUriOrPath === 'string' ? documentUriOrPath : documentUriOrPath.fsPath;

    this.arm({
      mutationId: payload.mutationId,
      filePath: fsPath,
      action: payload.action,
      expectedPayload,
      anchor: payload.anchor,
      armSessionToken: payload.armSessionToken,
      nextBaselineText
    }, targetRange);
  }

  /** A disarm refused for another change's id or token leaves that change's tracking as it is. */
  public disarm(mutationId?: string, armSessionToken?: string | null): boolean {
    const disarmed = this.stateMachine.disarm(mutationId, armSessionToken);
    if (disarmed || !this.stateMachine.currentTarget) {
      this.pendingClipboard = null;
      this.bridge?.resetPastedRange();
    }
    return disarmed;
  }

  public get currentTarget(): ArmedTarget | null {
    return this.stateMachine.currentTarget;
  }

  public onAppliedOnce(mutationId: string, callback: (appliedSnippet: string) => void): void {
    this.stateMachine.onAppliedOnce(mutationId, callback);
  }

  public complete(reason: string, liveText?: string): void {
    this.stateMachine.complete(reason, liveText);
  }
}

export const mutationTracker = new MutationTracker();
