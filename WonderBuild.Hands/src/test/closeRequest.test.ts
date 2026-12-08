import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { askBrainToClose } from '../launcher/closeRequest';
import { createConfiguredRouter } from '../commands/dispatcher';

/** The Brain answering through the router, as its window/closeAnswer request arrives over the pipe. */
async function answer(closing: boolean): Promise<void> {
  await createConfiguredRouter().dispatch({ jsonrpc: '2.0', id: 'a', method: 'window/closeAnswer', params: { closing } });
}

describe('Close App: the Brain answers before it closes', () => {
  it('closing when the Brain says it is closing', async () => {
    const outcome = await askBrainToClose(() => { void answer(true); }, () => true, 2000);
    assert.equal(outcome, 'closing');
  });

  it('cancelled when its user keeps it open', async () => {
    const outcome = await askBrainToClose(() => { void answer(false); }, () => true, 2000);
    assert.equal(outcome, 'cancelled');
  });

  it('no answer within the time: the Brain is left as it is', async () => {
    const outcome = await askBrainToClose(() => { }, () => true, 120);
    assert.equal(outcome, 'noAnswer');
  });

  it('a Brain from before the answer closes without one: its dropped connection counts as closing', async () => {
    let connected = true;
    const outcome = await askBrainToClose(() => { setTimeout(() => { connected = false; }, 20); }, () => connected, 2000);
    assert.equal(outcome, 'closing');
  });

  it('a late answer, after Hands stopped waiting, changes nothing', async () => {
    assert.equal(await askBrainToClose(() => { }, () => true, 50), 'noAnswer');
    await answer(false); // nobody waits: ignored, no throw
  });
});
