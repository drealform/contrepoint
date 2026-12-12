import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';

import { EditQueue, EditTicket } from '../commands/editQueue';

/** A promise the test resolves itself. */
function gate(): { promise: Promise<void>; open: () => void } {
  let open!: () => void;
  const promise = new Promise<void>((resolve) => { open = resolve; });
  return { promise, open };
}

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

describe('edit queue', () => {
  it('runs edit commands one at a time, in arrival order', async () => {
    const queue = new EditQueue(10_000);
    const log: string[] = [];
    const first = gate();

    const a = queue.run(async () => { log.push('a starts'); await first.promise; log.push('a ends'); }, true);
    const b = queue.run(() => { log.push('b starts'); }, true);
    await tick();
    assert.deepEqual(log, ['a starts']);

    first.open();
    await Promise.all([a, b]);
    assert.deepEqual(log, ['a starts', 'a ends', 'b starts']);
  });

  it('starts the next command when one has not committed by its time limit, and that one can no longer commit', async () => {
    const queue = new EditQueue(30);
    const stuck = gate();
    let committedLate: boolean | undefined;

    const a = queue.run(async (ticket) => { await stuck.promise; committedLate = ticket.tryCommit(); }, true);
    await queue.run(() => undefined, true); // would wait for good if the stuck command held the queue

    stuck.open();
    await a;
    assert.equal(committedLate, false);
  });

  it('answers a command that has not committed by its time limit with its expired answer, at once', async () => {
    const queue = new EditQueue(30);
    const stuck = gate();
    let committedLate: boolean | undefined;
    let finished = false;

    const answer = await queue.run(async (ticket) => {
      await stuck.promise;
      committedLate = ticket.tryCommit();
      finished = true;
      return 'applied';
    }, true, () => 'time limit');

    assert.equal(answer, 'time limit'); // while the stalled command still waits
    assert.equal(finished, false);
    stuck.open();
    await tick();
    assert.equal(committedLate, false);
  });

  it('answers a command whose time passes while it waits behind a long committed one, and never starts it', async () => {
    const queue = new EditQueue(30);
    const slow = gate();
    let startedLate = false;

    const first = queue.run(async (ticket) => { ticket.tryCommit(); await slow.promise; return 'saved'; }, true, () => 'time limit');
    const second = await queue.run(async () => { startedLate = true; return 'applied'; }, true, () => 'time limit');

    assert.equal(second, 'time limit'); // while the first one still runs
    slow.open();
    assert.equal(await first, 'saved');
    await tick();
    assert.equal(startedLate, false);
  });

  it('keeps the order: a command after an expired waiting one still waits for the one ahead of both', async () => {
    const queue = new EditQueue(30);
    const slow = gate();
    const log: string[] = [];

    const first = queue.run(async (ticket) => { ticket.tryCommit(); await slow.promise; log.push('first ends'); }, true);
    await queue.run(async () => { log.push('second runs'); }, true, () => undefined);
    const third = queue.run(async () => { log.push('third runs'); }, false);
    await tick();
    assert.deepEqual(log, []);

    slow.open();
    await Promise.all([first, third]);
    assert.deepEqual(log, ['first ends', 'third runs']);
  });

  it('passes on the error an expired answer throws', async () => {
    const queue = new EditQueue(30);
    const stuck = gate();

    await assert.rejects(
      queue.run(async () => { await stuck.promise; return 'x'; }, true, () => { throw new Error('too slow'); }),
      /too slow/);
    stuck.open();
  });

  it('keeps the result of a command that committed before its time limit, even when it ends after it', async () => {
    const queue = new EditQueue(30);
    const slow = gate();

    const run = queue.run(async (ticket) => {
      assert.equal(ticket.tryCommit(), true);
      await slow.promise;
      return 'applied';
    }, true, () => 'time limit');
    await new Promise((resolve) => setTimeout(resolve, 60));
    slow.open();

    assert.equal(await run, 'applied');
  });

  it('refuses a late commit once the next command started, even while the clock still reads the deadline', async () => {
    // CI (2026-12-10): the timer fired while Date.now() still equalled the deadline, and the late command committed
    // after the next one had started. A clock frozen at its start shows it every time.
    const queue = new EditQueue(10, () => 1_000);
    const stuck = gate();
    let committedLate: boolean | undefined;
    let liveLate: boolean | undefined;

    const a = queue.run(async (ticket) => { await stuck.promise; liveLate = ticket.isLive; committedLate = ticket.tryCommit(); }, true);
    await queue.run(() => undefined, true);

    stuck.open();
    await a;
    assert.equal(liveLate, false);
    assert.equal(committedLate, false);
  });

  it('a ticket that committed is not expired', () => {
    const ticket = new EditTicket(Number.POSITIVE_INFINITY);
    assert.equal(ticket.tryCommit(), true);
    assert.equal(ticket.expire(), false);
    assert.equal(ticket.isLive, true);
    assert.equal(ticket.tryCommit(), true);
  });

  it('holds the next command while a committed one finishes past its time limit', async () => {
    const queue = new EditQueue(20);
    const saving = gate();
    let bStarted = false;

    const a = queue.run(async (ticket) => { assert.equal(ticket.tryCommit(), true); await saving.promise; }, true);
    const b = queue.run(() => { bStarted = true; }, true);
    await new Promise((resolve) => setTimeout(resolve, 60));
    assert.equal(bStarted, false);

    saving.open();
    await Promise.all([a, b]);
    assert.equal(bStarted, true);
  });

  it('holds the next command while one that cannot stop part-way runs past the time limit', async () => {
    const queue = new EditQueue(20);
    const running = gate();
    let bStarted = false;

    const a = queue.run(async () => { await running.promise; }, false);
    const b = queue.run(() => { bStarted = true; }, true);
    await new Promise((resolve) => setTimeout(resolve, 60));
    assert.equal(bStarted, false);

    running.open();
    await Promise.all([a, b]);
  });

  it('starts the next command after one that failed, and passes the failure to its caller', async () => {
    const queue = new EditQueue(10_000);

    await assert.rejects(queue.run(() => { throw new Error('locate failed'); }, true), /locate failed/);
    assert.equal(await queue.run(() => 'next', true), 'next');
  });

  it('counts the time limit from arrival, so a command that waited too long cannot commit', async () => {
    let clock = 0;
    const queue = new EditQueue(1000, () => clock);
    const first = gate();

    const a = queue.run(async () => { await first.promise; }, false);
    const b = queue.run((ticket) => ticket.tryCommit(), true);
    clock = 2000;
    first.open();
    await a;

    assert.equal(await b, false);
  });

  it('an unlimited ticket always commits', () => {
    assert.equal(EditTicket.unlimited().tryCommit(), true);
  });
});
