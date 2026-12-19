import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { coalesceOpen } from '../utils/openCoalescer';

describe('coalesceOpen', () => {
  const setup = () => {
    const log: string[] = [];
    let release!: () => void;
    const open = (reason: string) => { log.push(`open:${reason}`); return new Promise<void>((r) => { release = r; }); };
    const attach = async (reason: string) => { log.push(`attach:${reason}`); };
    return { log, open: coalesceOpen<string>('command', open, attach), release: () => release() };
  };

  it('runs one open for concurrent calls and allows a new one afterwards', async () => {
    const { log, open, release } = setup();
    const a = open('command');
    const b = open('command');
    release();
    await Promise.all([a, b]);
    assert.deepEqual(log, ['open:command']);
    const c = open('startup');
    release();
    await c;
    assert.deepEqual(log, ['open:command', 'open:startup']);
  });

  it('attaches for a command call that arrives during a startup open', async () => {
    const { log, open, release } = setup();
    const a = open('startup');
    const b = open('command');
    release();
    await Promise.all([a, b]);
    assert.deepEqual(log, ['open:startup', 'attach:command']);
  });
});
