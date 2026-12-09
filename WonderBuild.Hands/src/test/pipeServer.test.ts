import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as net from 'net';
import * as os from 'os';
import * as path from 'path';
import { NamedPipeServer, removeStaleUnixSocket } from '../ipc/pipeServer';
import { CommandRouter, requireParam } from '../ipc/commandRouter';
import { EditQueue } from '../commands/editQueue';

function pipePath(): string {
  const name = `wb-test-${process.pid}-${Date.now()}-${Math.random().toString(36).slice(2)}`;
  return process.platform === 'win32' ? `\\\\.\\pipe\\${name}` : path.join(os.tmpdir(), `${name}.sock`);
}

/** A connected client that keeps reading, as the Brain does: a socket that never reads never notices the far end closing. */
function connect(pipe: string): Promise<net.Socket> {
  return new Promise((resolve, reject) => {
    const socket = net.connect(pipe, () => resolve(socket));
    socket.once('error', reject);
    socket.resume();
  });
}

/** Sends one JSON-RPC request, as the Brain's handshake does first. */
function send(socket: net.Socket, id: string): void {
  socket.write(JSON.stringify({ jsonrpc: '2.0', id, method: 'host/getInfo' }) + '\n');
}

/** The ids of the responses the socket has received so far. */
function responseIds(socket: net.Socket): string[] {
  const ids: string[] = [];
  let buffer = '';
  socket.on('data', (chunk: Buffer) => {
    buffer += chunk.toString('utf8');
    let at: number;
    while ((at = buffer.indexOf('\n')) !== -1) {
      const line = buffer.slice(0, at);
      buffer = buffer.slice(at + 1);
      if (line.trim()) ids.push(String(JSON.parse(line).id));
    }
  });
  return ids;
}

function closed(socket: net.Socket, timeoutMs = 2000): Promise<void> {
  return new Promise((resolve, reject) => {
    if (socket.destroyed) return resolve();
    const timer = setTimeout(() => reject(new Error('socket did not close in time')), timeoutMs);
    socket.once('close', () => {
      clearTimeout(timer);
      resolve();
    });
  });
}

function waitFor(condition: () => boolean, timeoutMs = 2000): Promise<void> {
  const started = Date.now();
  return new Promise((resolve, reject) => {
    const timer = setInterval(() => {
      if (condition()) {
        clearInterval(timer);
        resolve();
      } else if (Date.now() - started > timeoutMs) {
        clearInterval(timer);
        reject(new Error('condition not met in time'));
      }
    }, 10);
  });
}

describe('removeStaleUnixSocket', () => {
  it('never touches Windows pipes, and leaves a path alone when nothing is there', async () => {
    assert.equal(await removeStaleUnixSocket('\\\\.\\pipe\\anything', 'win32'), false);
    assert.equal(await removeStaleUnixSocket(path.join(os.tmpdir(), `wb-missing-${Date.now()}.sock`), 'linux'), false);
  });

  it('leaves a socket that a server answers on', async () => {
    const pipe = pipePath();
    const server = new NamedPipeServer(pipe, new CommandRouter(), () => {});
    try {
      await server.listen();
      assert.equal(await removeStaleUnixSocket(pipe, 'linux'), false);
    } finally {
      server.dispose();
    }
  });
});

describe('NamedPipeServer.listen', () => {
  it('resolves once listening, and rejects with EADDRINUSE when the pipe is already served', async () => {
    const pipe = pipePath();
    const first = new NamedPipeServer(pipe, new CommandRouter(), () => {});
    const second = new NamedPipeServer(pipe, new CommandRouter(), () => {});
    try {
      await first.listen();
      await assert.rejects(second.listen(), (err: NodeJS.ErrnoException) => err.code === 'EADDRINUSE');

      const client = await connect(pipe);
      client.destroy();
    } finally {
      first.dispose();
      second.dispose();
    }
  });
});

describe('NamedPipeServer', () => {
  it('closes the previous Brain connection when a new one arrives', async () => {
    const pipe = pipePath();
    let connections = 0;
    const server = new NamedPipeServer(pipe, new CommandRouter(), () => {}, () => { connections++; });
    await server.listen();

    const sockets: net.Socket[] = [];
    try {
      const first = await connect(pipe);
      sockets.push(first);
      first.on('error', () => {});
      send(first, '1');
      await waitFor(() => connections === 1);

      const second = await connect(pipe);
      sockets.push(second);
      second.on('error', () => {});
      send(second, '1');
      await waitFor(() => connections === 2);

      await closed(first);
      assert.ok(!second.destroyed);
      assert.ok(server.isConnected, 'the new connection stays the active one');
    } finally {
      sockets.forEach((s) => s.destroy());
      server.dispose();
    }
  });

  it('a connection that sends nothing, such as a stale-socket probe, leaves the live Brain connected', async () => {
    const pipe = pipePath();
    let connections = 0;
    const server = new NamedPipeServer(pipe, new CommandRouter(), () => {}, () => { connections++; });
    await server.listen();

    const sockets: net.Socket[] = [];
    try {
      const brain = await connect(pipe);
      sockets.push(brain);
      brain.on('error', () => {});
      const answered = responseIds(brain);
      send(brain, 'handshake');
      await waitFor(() => connections === 1 && answered.length === 1);

      // Another window finds the socket in use and probes it (on Windows the probe is skipped; forced here).
      assert.equal(await removeStaleUnixSocket(pipe, 'linux'), false);
      const silent = await connect(pipe);
      sockets.push(silent);
      silent.on('error', () => {});
      silent.destroy();
      await new Promise((r) => setTimeout(r, 100));

      assert.ok(!brain.destroyed, 'the live Brain socket stays open');
      assert.ok(server.isConnected);
      assert.equal(connections, 1, 'a probe is not a new Brain');
      send(brain, 'after-probe');
      await waitFor(() => answered.includes('after-probe'));
    } finally {
      sockets.forEach((s) => s.destroy());
      server.dispose();
    }
  });

  it('a second Brain takes over only with its first frame', async () => {
    const pipe = pipePath();
    let connections = 0;
    const server = new NamedPipeServer(pipe, new CommandRouter(), () => {}, () => { connections++; });
    await server.listen();

    const sockets: net.Socket[] = [];
    try {
      const first = await connect(pipe);
      sockets.push(first);
      first.on('error', () => {});
      send(first, '1');
      await waitFor(() => connections === 1);

      const second = await connect(pipe);
      sockets.push(second);
      second.on('error', () => {});
      const answered = responseIds(second);
      await new Promise((r) => setTimeout(r, 50));
      assert.ok(!first.destroyed, 'connecting alone does not displace the Brain');
      assert.equal(connections, 1);

      send(second, 'takeover');
      await closed(first);
      await waitFor(() => answered.includes('takeover'));
      assert.equal(connections, 2);
      assert.ok(!second.destroyed);
      assert.ok(server.isConnected);
    } finally {
      sockets.forEach((s) => s.destroy());
      server.dispose();
    }
  });

  it('a slow request does not hold back a quick one that came in the same chunk', async () => {
    const pipe = pipePath();
    let finishSlow!: () => void;
    const slowDone = new Promise<void>((resolve) => { finishSlow = resolve; });
    const router = new CommandRouter()
      .register('workspace/getSymbolMap', async () => { await slowDone; return 'map'; })
      .register('window/closeAnswer', () => true);
    const server = new NamedPipeServer(pipe, router, () => {});
    await server.listen();

    const sockets: net.Socket[] = [];
    try {
      const brain = await connect(pipe);
      sockets.push(brain);
      brain.on('error', () => {});
      const answered = responseIds(brain);
      brain.write(
        JSON.stringify({ jsonrpc: '2.0', id: 'slow', method: 'workspace/getSymbolMap' }) + '\n' +
        JSON.stringify({ jsonrpc: '2.0', id: 'quick', method: 'window/closeAnswer', params: { closing: true } }) + '\n');

      await waitFor(() => answered.includes('quick'));
      assert.deepEqual(answered, ['quick'], 'the slow request is still running');
      finishSlow();
      await waitFor(() => answered.includes('slow'));
    } finally {
      finishSlow();
      sockets.forEach((s) => s.destroy());
      server.dispose();
    }
  });

  it('runs a notification without answering it', async () => {
    const pipe = pipePath();
    const notified: unknown[] = [];
    const router = new CommandRouter()
      .register('window/note', (params) => { notified.push(params?.n); })
      .register('host/getInfo', () => ({}));
    const server = new NamedPipeServer(pipe, router, () => {});
    await server.listen();

    const sockets: net.Socket[] = [];
    try {
      const brain = await connect(pipe);
      sockets.push(brain);
      brain.on('error', () => {});
      const answered = responseIds(brain);
      brain.write(
        JSON.stringify({ jsonrpc: '2.0', method: 'window/note', params: { n: 1 } }) + '\n' +
        JSON.stringify({ jsonrpc: '2.0', id: null, method: 'window/note', params: { n: 2 } }) + '\n' +
        JSON.stringify({ jsonrpc: '2.0', method: 'window/unknownNote' }) + '\n');
      await new Promise((r) => setTimeout(r, 50));
      send(brain, 'after');

      await waitFor(() => answered.includes('after'));
      await new Promise((r) => setTimeout(r, 50));
      assert.deepEqual(answered, ['after'], 'notifications, known or not, get no response');
      assert.deepEqual(notified, [1, 2]);
    } finally {
      sockets.forEach((s) => s.destroy());
      server.dispose();
    }
  });

  it('runs two edits that came in the same chunk in their order', async () => {
    const pipe = pipePath();
    const queue = new EditQueue(10_000);
    const steps: string[] = [];
    // As the dispatcher's edit handlers: check the params, then enter the edit queue before any await.
    const router = new CommandRouter().register('editor/applyMutation', async (params) => {
      const n = requireParam(params?.n, 'n');
      return await queue.run(async () => {
        steps.push(`start ${n}`);
        await new Promise((r) => setTimeout(r, n === 1 ? 50 : 0));
        steps.push(`end ${n}`);
        return n;
      }, false);
    });
    const server = new NamedPipeServer(pipe, router, () => {});
    await server.listen();

    const sockets: net.Socket[] = [];
    try {
      const brain = await connect(pipe);
      sockets.push(brain);
      brain.on('error', () => {});
      const answered = responseIds(brain);
      brain.write(
        JSON.stringify({ jsonrpc: '2.0', id: 'e1', method: 'editor/applyMutation', params: { n: 1 } }) + '\n' +
        JSON.stringify({ jsonrpc: '2.0', id: 'e2', method: 'editor/applyMutation', params: { n: 2 } }) + '\n');

      await waitFor(() => answered.length === 2);
      assert.deepEqual(steps, ['start 1', 'end 1', 'start 2', 'end 2']);
      assert.deepEqual(answered, ['e1', 'e2']);
    } finally {
      sockets.forEach((s) => s.destroy());
      server.dispose();
    }
  });

  it('a connection whose first message is not JSON-RPC is answered with an error and does not displace the Brain', async () => {
    const pipe = pipePath();
    let connections = 0;
    const server = new NamedPipeServer(pipe, new CommandRouter(), () => {}, () => { connections++; });
    await server.listen();

    const sockets: net.Socket[] = [];
    try {
      const brain = await connect(pipe);
      sockets.push(brain);
      brain.on('error', () => {});
      send(brain, '1');
      await waitFor(() => connections === 1);

      const other = await connect(pipe);
      sockets.push(other);
      other.on('error', () => {});
      const answered = responseIds(other);
      other.write('{"hello":"world"}\n');
      await waitFor(() => answered.length === 1);

      assert.equal(answered[0], 'unknown');
      assert.ok(!brain.destroyed);
      assert.equal(connections, 1);
    } finally {
      sockets.forEach((s) => s.destroy());
      server.dispose();
    }
  });
});
