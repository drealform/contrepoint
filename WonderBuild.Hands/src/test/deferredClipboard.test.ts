import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';

import { MutationTracker, ArmedTarget } from '../tracking/mutationTracker';
import { MutationDisarmedEventPayload } from '../ipc/types';
import { stub } from './stubs';

function target(id: string): ArmedTarget {
  return { mutationId: id, filePath: '/workspace/src/A.ts', targetFileName: 'a.ts', action: 'ReplaceBlock', expectedPayload: `// ${id}` };
}

/**
 * On Wayland the armed change is copied once the window gets focus (flushClipboard). A tracker with a change waiting
 * for that copy, the disarm events it sends, and the error messages it shows.
 */
function waitingTracker(armed: ArmedTarget) {
  const tracker = new MutationTracker();
  const disarmed: MutationDisarmedEventPayload[] = [];
  const errors: string[] = [];
  (tracker as any).disarmEmitter = (payload: MutationDisarmedEventPayload) => disarmed.push(payload);
  stub(vscode.window, 'showErrorMessage', async (message: string) => { errors.push(message); return undefined; });
  tracker.arm(armed);
  (tracker as any).pendingClipboard = armed;
  return { tracker, disarmed, errors, flush: () => (tracker as any).flushClipboard() as Promise<void> };
}

describe('Deferred clipboard copy', () => {
  it('releases the change, tells the Brain and shows the error when the late copy fails', async () => {
    const armed = target('mut-1');
    const { tracker, disarmed, errors, flush } = waitingTracker(armed);
    stub(vscode.env.clipboard, 'writeText', async () => { throw new Error('denied'); });

    await flush();

    assert.equal(tracker.currentTarget, null);
    assert.deepEqual(disarmed.map(d => [d.mutationId, d.reason]), [['mut-1', 'ClipboardFailed']]);
    assert.equal(errors.length, 1);
  });

  it('says nothing about a change replaced while the copy ran', async () => {
    const armed = target('mut-1');
    const next = target('mut-2');
    const { tracker, disarmed, errors, flush } = waitingTracker(armed);
    stub(vscode.env.clipboard, 'writeText', async () => {
      tracker.arm(next);
      throw new Error('denied');
    });

    await flush();

    assert.equal(tracker.currentTarget, next);
    assert.deepEqual(disarmed, []);
    assert.deepEqual(errors, []);
  });
});
