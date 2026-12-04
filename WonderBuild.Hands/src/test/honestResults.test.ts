import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { CommandRouter } from '../ipc/commandRouter';
import { revertedFailure } from '../commands/editorCommands';

describe('results are never invented', () => {
  it('a handler with nothing to return answers null instead of a success', async () => {
    const router = new CommandRouter().register('test/void', async () => undefined);
    const res = await router.dispatch({ jsonrpc: '2.0', id: '1', method: 'test/void', params: {} });
    assert.equal(res.result, null);
  });

  it('reports a failed revert as not reverted, with its own stage', () => {
    const reverted = revertedFailure(true, 'Persist', 'Save refused.');
    assert.equal(reverted.success, false);
    assert.equal(reverted.wasReverted, true);
    assert.equal(reverted.failureStage, 'Persist');
    assert.ok(reverted.reason?.includes('Save refused.'), 'the cause is kept');
    const notReverted = revertedFailure(false, 'Persist', 'Save refused.');
    assert.equal(notReverted.wasReverted, false);
    assert.equal(notReverted.failureStage, 'Revert');
  });
});
