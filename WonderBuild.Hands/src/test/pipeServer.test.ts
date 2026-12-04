import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as net from 'net';
import * as os from 'os';
import * as path from 'path';
import { NamedPipeServer, removeStaleUnixSocket } from '../ipc/pipeServer';
import { CommandRouter } from '../ipc/commandRouter';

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
    server.start();
    await new Promise((r) => setTimeout(r, 50));

    const sockets: net.Socket[] = [];
    try {
      const first = await connect(pipe);
      sockets.push(first);
      first.on('error', () => {});
      await waitFor(() => connections === 1);

      const second = await connect(pipe);
      sockets.push(second);
      second.on('error', () => {});
      await waitFor(() => connections === 2);

      await closed(first);
      assert.ok(!second.destroyed);
      assert.ok(server.isConnected, 'the new connection stays the active one');
    } finally {
      sockets.forEach((s) => s.destroy());
      server.dispose();
    }
  });
});
