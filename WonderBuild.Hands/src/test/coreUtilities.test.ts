import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { JsonRpcStreamReader, LineTooLongError } from '../ipc/streamReader';

describe('streamReader (IPC framing & fragmentation)', () => {
  it('buffers fragments, splits chunked messages, and supports clear()', () => {
    const reader = new JsonRpcStreamReader();

    // 1. Buffers fragments until newline
    assert.deepEqual(reader.append('{"jsonrpc":'), []);
    assert.deepEqual(reader.append('"2.0", "id":'), []);
    assert.deepEqual(reader.append('"1"}\n{"jsonrpc":"2.0"'), ['{"jsonrpc":"2.0", "id":"1"}']);
    assert.deepEqual(reader.append(',"id":"2"}\n'), ['{"jsonrpc":"2.0","id":"2"}']);

    // 2. Multiple messages in single packet with empty lines
    assert.deepEqual(reader.append('\n\n{"id":"3"}\n{"id":"4"}\n{"partial":'), ['{"id":"3"}', '{"id":"4"}']);

    // 3. clear() discards dangling partial buffer
    reader.clear();
    assert.deepEqual(reader.append('{"id":"5"}\n'), ['{"id":"5"}']);
  });

  it('keeps a multi-byte character split across two chunks intact', () => {
    const reader = new JsonRpcStreamReader();
    const text = '{"t":"a—b中"}';
    const bytes = Buffer.from(text + '\n', 'utf8');
    const emDash = bytes.indexOf(0xe2);
    const cjk = bytes.indexOf(0xe4);

    assert.deepEqual(reader.append(bytes.subarray(0, emDash + 1)), []);
    assert.deepEqual(reader.append(bytes.subarray(emDash + 1, cjk + 2)), []);
    assert.deepEqual(reader.append(bytes.subarray(cjk + 2)), [text]);
  });

  it('refuses a line longer than its limit, finished or not, and starts over after it', () => {
    const reader = new JsonRpcStreamReader(10);
    assert.deepEqual(reader.append('0123456789\n'), ['0123456789']);
    assert.throws(() => reader.append('01234567890\n'), LineTooLongError);
    assert.deepEqual(reader.append('{"id":"1"}\n'), ['{"id":"1"}'], 'nothing of the long line is kept');
    assert.throws(() => reader.append('0123456789A'), LineTooLongError, 'the unfinished rest counts too');
    reader.maxLineLength = 20;
    assert.deepEqual(reader.append('0123456789ABCDE\n'), ['0123456789ABCDE']);
  });

  it('clear() drops a pending partial byte sequence', () => {
    const reader = new JsonRpcStreamReader();
    reader.append(Buffer.from([0xe2, 0x80]));
    reader.clear();

    assert.deepEqual(reader.append(Buffer.from('{"id":"1"}\n')), ['{"id":"1"}']);
  });
});
