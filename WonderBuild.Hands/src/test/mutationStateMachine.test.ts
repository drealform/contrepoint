import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { MutationStateMachine, ArmedTarget } from '../tracking/mutationStateMachine';
import { MutationStatusEventPayload } from '../ipc/types';

describe('MutationStateMachine', () => {
  const dummyTarget: ArmedTarget = {
    mutationId: 'mut-123',
    filePath: 'C:/Dev/Test.cs',
    targetFileName: 'test.cs',
    action: 'ReplaceBlock',
    expectedPayload: 'console.log("applied");'
  };

  it('transitions to Applied and triggers callbacks upon notifyExplicitSave', () => {
    const sm = new MutationStateMachine();
    const events: MutationStatusEventPayload[] = [];
    let appliedSnippet: string | null = null;

    sm.setEmitter((event) => {
      events.push(event);
    });

    sm.onAppliedOnce('mut-123', (snippet) => {
      appliedSnippet = snippet;
    });

    sm.arm(dummyTarget);
    sm.notifyPastedOrModified();
    sm.notifyExplicitSave();

    assert.equal(events.length, 1);
    const emittedEvent = events[0];
    assert.equal(emittedEvent.state, 'Applied');
    assert.equal(emittedEvent.mutationId, 'mut-123');
    assert.equal(appliedSnippet, dummyTarget.expectedPayload);
    assert.equal(sm.currentTarget, null);
  });

  it('keeps an arm when a disarm names the same change id with another arm token', () => {
    const sm = new MutationStateMachine();
    sm.arm({ ...dummyTarget, armSessionToken: 'B6F1C2D0-0000-4000-8000-00000000000B' });

    // A stale disarm from another session whose change has the same id.
    assert.equal(sm.disarm('mut-123', 'a6f1c2d0-0000-4000-8000-00000000000a'), false);
    assert.equal(sm.currentTarget?.mutationId, 'mut-123');

    assert.equal(sm.disarm('mut-123', 'b6f1c2d0-0000-4000-8000-00000000000b'), true); // GUID case differs across runtimes
    assert.equal(sm.currentTarget, null);
  });

  it('disarms by change id alone when the disarm carries no token', () => {
    for (const token of [undefined, null, '00000000-0000-0000-0000-000000000000']) {
      const sm = new MutationStateMachine();
      sm.arm({ ...dummyTarget, armSessionToken: 'b6f1c2d0-0000-4000-8000-00000000000b' });
      assert.equal(sm.disarm('mut-123', token), true);
    }
  });

  it('does not complete on notifyExplicitSave if no edit was matched', () => {
    const sm = new MutationStateMachine();
    const events: MutationStatusEventPayload[] = [];
    sm.setEmitter((event) => events.push(event));

    sm.arm(dummyTarget);
    sm.notifyExplicitSave();

    assert.equal(events.length, 0);
    assert.notEqual(sm.currentTarget, null);
  });

  it('requires explicit save to complete: a paste alone does not mark the change applied', () => {
    const sm = new MutationStateMachine();
    const events: MutationStatusEventPayload[] = [];
    sm.setEmitter((event) => events.push(event));

    sm.arm(dummyTarget);
    sm.notifyPastedOrModified();

    assert.equal(events.length, 0);
    assert.notEqual(sm.currentTarget, null);

    sm.notifyExplicitSave();
    assert.equal(events.length, 1);
    assert.equal(events[0].state, 'Applied');
    assert.equal(sm.currentTarget, null);
  });
  it('tracks the matched edit flag: set by a paste, cleared by disarm and by resetMatchedEdit (which then blocks save)', () => {
    const sm = new MutationStateMachine();
    sm.arm(dummyTarget);
    assert.equal(sm.isMatchedEdit, false);
    sm.notifyPastedOrModified();
    assert.equal(sm.isMatchedEdit, true);
    sm.disarm();
    assert.equal(sm.isMatchedEdit, false);

    sm.arm(dummyTarget);
    sm.notifyPastedOrModified();
    sm.resetMatchedEdit();
    assert.equal(sm.isMatchedEdit, false);
    sm.notifyExplicitSave();
    assert.equal(sm.currentTarget, dummyTarget);
  });
});