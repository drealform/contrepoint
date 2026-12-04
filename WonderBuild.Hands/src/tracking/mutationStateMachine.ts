import { MutationAction, MutationStatusEventPayload } from '../ipc/types';
import { normalizeText } from '../core/baselineDiff';

export interface ArmedTarget {
  mutationId: string;
  filePath: string;
  targetFileName: string;
  action: MutationAction;
  expectedPayload: string;
  anchor?: string;
  armSessionToken?: string | null;
  /** The change baseline once this change is applied; undefined takes the file's text when it completes. */
  nextBaselineText?: string;
}

export type StatusEmitter = (payload: MutationStatusEventPayload) => void;

/** Idle: nothing armed. Armed: a change is armed and its edit not seen yet. Edited: the expected edit was seen, awaiting save. */
export type TrackerState = 'Idle' | 'Armed' | 'Edited';

/** An arm token that names an arm; the Brain sends none, or the empty GUID, to disarm by change id alone. */
function isToken(token: string | null | undefined): boolean {
  return !!token && token !== '00000000-0000-0000-0000-000000000000';
}

export class MutationStateMachine {
  private target: ArmedTarget | null = null;
  private hasMatchedEdit = false;
  private statusEmitter: StatusEmitter | null = null;
  private readonly appliedListeners = new Map<string, (appliedSnippet: string) => void>();

  public setEmitter(emitter: StatusEmitter): void {
    this.statusEmitter = emitter;
  }

  public arm(target: ArmedTarget): void {
    this.target = target;
    this.hasMatchedEdit = false;
  }

  public get currentTarget(): ArmedTarget | null {
    return this.target;
  }

  public get state(): TrackerState {
    if (!this.target) return 'Idle';
    return this.hasMatchedEdit ? 'Edited' : 'Armed';
  }

  public get isMatchedEdit(): boolean {
    return this.hasMatchedEdit;
  }

  public onAppliedOnce(mutationId: string, callback: (appliedSnippet: string) => void): void {
    this.appliedListeners.set(mutationId, callback);
  }

  public resetMatchedEdit(): void {
    this.hasMatchedEdit = false;
  }

  /** The expected edit was seen. Only a save completes the change (notifyExplicitSave). */
  public notifyPastedOrModified(): void {
    if (!this.target) return;
    this.hasMatchedEdit = true;
  }

  public notifyExplicitSave(liveText?: string): void {
    if (!this.target || !this.hasMatchedEdit) return;
    this.complete('Saved', liveText);
  }

  /**
   * Releases the armed change. A disarm that names a change id or an arm token releases it only when they are its own:
   * mutation ids recur across tasks and sessions, and a stale disarm from one must not drop another's arm.
   */
  public disarm(mutationId?: string, armSessionToken?: string | null): boolean {
    if (!this.target) {
      return false;
    }
    if (mutationId && this.target.mutationId !== mutationId) {
      return false;
    }
    if (isToken(armSessionToken) && isToken(this.target.armSessionToken)
        && armSessionToken!.toLowerCase() !== this.target.armSessionToken!.toLowerCase()) {
      return false;
    }

    this.appliedListeners.delete(this.target.mutationId);
    this.target = null;
    this.hasMatchedEdit = false;
    return true;
  }

  /** liveText: the file's text now, the next baseline when the armed change carries none. */
  public complete(reason: string, liveText?: string): void {
    if (!this.target) return;
    const completed = this.target;

    this.target = null;
    this.hasMatchedEdit = false;

    const cb = this.appliedListeners.get(completed.mutationId);
    if (cb) {
      cb(completed.expectedPayload);
      this.appliedListeners.delete(completed.mutationId);
    }

    this.statusEmitter?.({
      mutationId: completed.mutationId,
      state: 'Applied',
      filePath: completed.filePath,
      reason,
      armSessionToken: completed.armSessionToken,
      nextBaselineText: completed.nextBaselineText ?? (liveText === undefined ? null : normalizeText(liveText))
    });
  }
}