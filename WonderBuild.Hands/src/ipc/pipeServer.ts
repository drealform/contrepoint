import * as fs from 'fs';
import * as net from 'net';
import { CommandRouter } from './commandRouter';
import { JsonRpcStreamReader } from './streamReader';
import { JsonRpcRequest, JsonRpcResponse } from '../ipc/types';

/**
 * On Linux and macOS a pipe is a socket file, which outlives a process that crashed: listening then fails with
 * EADDRINUSE although nobody serves it. Removes such a file when nothing accepts a connection on it; returns true when
 * it removed one (the caller can listen again). Windows pipes vanish with their process, so this does nothing there.
 */
export function removeStaleUnixSocket(pipePath: string, platform: NodeJS.Platform = process.platform): Promise<boolean> {
  if (platform === 'win32') return Promise.resolve(false);
  return new Promise((resolve) => {
    const probe = net.connect(pipePath);
    probe.once('connect', () => {
      probe.destroy();
      resolve(false);
    });
    probe.once('error', (err: NodeJS.ErrnoException) => {
      if (err.code !== 'ECONNREFUSED') return resolve(false);
      try {
        fs.unlinkSync(pipePath);
        resolve(true);
      } catch {
        resolve(false);
      }
    });
  });
}

/** A JSON-RPC 2.0 message (request, notification or response), as the Brain sends. */
function isJsonRpcFrame(message: unknown): boolean {
  return typeof message === 'object' && message !== null && (message as { jsonrpc?: unknown }).jsonrpc === '2.0';
}

/** A JSON-RPC notification: no id (or a null one, which the Brain never sends for a request), so it gets no answer. */
function isNotification(req: JsonRpcRequest): boolean {
  const id: unknown = req.id;
  return id === undefined || id === null;
}

export class NamedPipeServer {
  private server: net.Server | null = null;
  private activeSocket: net.Socket | null = null;
  /** Connections that have not sent their first JSON-RPC frame yet: not the Brain's (see createServer). */
  private readonly pendingSockets = new Set<net.Socket>();

  constructor(
    private readonly pipeName: string,
    private readonly router: CommandRouter,
    private readonly log: (msg: string) => void,
    private readonly onConnected?: () => void
  ) {}

  /** Starts listening without waiting; a failure to listen is only logged. */
  public start(): void {
    this.listen().catch(() => {
      // Logged by the server's error handler
    });
  }

  /**
   * Starts listening; resolves once the pipe accepts connections and rejects when it cannot be created (code
   * EADDRINUSE when another process already serves this pipe name). A failed server is closed.
   */
  public listen(): Promise<void> {
    return new Promise((resolve, reject) => {
      this.createServer();
      const server = this.server!;
      const onStartupError = (err: Error) => {
        server.close();
        if (this.server === server) this.server = null;
        reject(err);
      };
      server.once('error', onStartupError);
      server.listen(this.pipeName, () => {
        server.off('error', onStartupError);
        this.log(`Pipe server listening on: ${this.pipeName}`);
        resolve();
      });
    });
  }

  /**
   * Makes the socket the Brain's connection. The newest Brain wins: an older connection would otherwise keep running
   * commands while no longer getting notifications. Its own close handler leaves the new socket alone (it only clears
   * itself).
   */
  private promote(socket: net.Socket): void {
    this.pendingSockets.delete(socket);
    const previous = this.activeSocket;
    if (previous && previous !== socket && !previous.destroyed) {
      this.log('Closing the previous Brain connection: a new one replaced it.');
      previous.destroy();
    }
    this.activeSocket = socket;
    this.log('Brain connected via Named Pipe!');
    this.onConnected?.();
  }

  private createServer(): void {
    this.server = net.createServer((socket: net.Socket) => {
      // INVARIANT: a connection becomes the Brain's only with its first JSON-RPC frame (the Brain speaks first: its
      // handshake starts with host/getInfo). A connection that sends nothing, such as another window's stale-socket
      // probe (removeStaleUnixSocket), must not cut the live Brain off.
      let promoted = false;
      this.pendingSockets.add(socket);
      const streamReader = new JsonRpcStreamReader();

      const cleanup = () => {
        this.pendingSockets.delete(socket);
        if (this.activeSocket === socket) {
          this.activeSocket = null;
          streamReader.clear();
          this.log('Brain socket disconnected.');
        }
      };

      socket.on('error', (err: Error) => {
        this.log(`Socket error: ${err.message}`);
        cleanup();
      });

      socket.on('close', cleanup);

      // INVARIANT: the messages of one chunk are dispatched in order but not awaited in turn: a slow request (a symbol
      // map) must not hold back a quick one that came with it (a close answer the Brain waits 2 s for). Edit commands
      // keep their order because each handler enters the edit queue synchronously when it is dispatched.
      socket.on('data', (chunk: Buffer | string) => {
        const rawMessages = streamReader.append(chunk);

        for (const message of rawMessages) {
          try {
            const req: JsonRpcRequest = JSON.parse(message);
            if (!promoted) {
              if (!isJsonRpcFrame(req) || socket.destroyed) {
                this.sendResponse(socket, { jsonrpc: '2.0', id: 'unknown', error: { code: -32600, message: 'Invalid Request: not a JSON-RPC 2.0 message.' } });
                continue;
              }
              promoted = true;
              this.promote(socket);
            }
            const method = req.method || 'unknown';
            this.log(`Received command: ${method} (id: ${req.id})`);

            void this.answer(socket, req, method);
          } catch (err: unknown) {
            const errMsg = err instanceof Error ? err.message : String(err);
            this.log(`Parse error: ${errMsg}`);
            this.sendResponse(socket, {
              jsonrpc: '2.0',
              id: 'unknown',
              error: { code: -32700, message: `Parse error: ${errMsg}` }
            });
          }
        }
      });
    });

    this.server.on('error', (err: Error & { code?: string }) => {
      this.log(`Server error: ${err.message} (code: ${err.code})`);
    });
  }

  /**
   * Runs one message and sends its response. A notification (no id) is run but never answered, as JSON-RPC 2.0
   * requires; its failure is only logged. Never rejects.
   */
  private async answer(socket: net.Socket, req: JsonRpcRequest, method: string): Promise<void> {
    const notification = isNotification(req);
    try {
      const res = await this.router.dispatch(req);
      if (!notification) this.sendResponse(socket, res);
      else if (res.error) this.log(`Notification ${method} failed: ${res.error.message}`);
    } catch (err: unknown) {
      const errMsg = err instanceof Error ? err.message : String(err);
      this.log(`Command ${method} failed: ${errMsg}`);
      if (!notification) this.sendResponse(socket, { jsonrpc: '2.0', id: req.id, error: { code: -32603, message: errMsg } });
    }
  }

  public notify(method: string, params: any): void {
    if (this.activeSocket && !this.activeSocket.destroyed) {
      this.sendRaw({ jsonrpc: '2.0', method, params });
    } else {
      this.log(`[IPC Outbound WARN] Cannot send '${method}': Brain socket not connected.`);
    }
  }

  public get isConnected(): boolean {
    return this.activeSocket !== null && !this.activeSocket.destroyed;
  }

  public get socket(): net.Socket | null {
    return this.activeSocket;
  }

  /**
   * Closes the bridge without closing the Brain: a connected Brain is told this window is leaving
   * (window/hostDetaching), so it stays open and waits for a window to ask for it. Resolves once the notification is
   * written, or after a short wait.
   */
  public detach(timeoutMs = 500): Promise<void> {
    const socket = this.activeSocket;
    this.activeSocket = null;
    this.closePendingSockets();
    if (this.server) {
      this.server.close();
      this.server = null;
    }
    if (!socket || socket.destroyed) {
      this.log('Pipe server closed.');
      return Promise.resolve();
    }
    this.log('Pipe server closed; the app was told this window is leaving and stays open.');
    return new Promise((resolve) => {
      const timer = setTimeout(() => {
        socket.destroy();
        resolve();
      }, timeoutMs);
      socket.end(JSON.stringify({ jsonrpc: '2.0', method: 'window/hostDetaching', params: {} }) + '\n', () => {
        clearTimeout(timer);
        resolve();
      });
    });
  }

  public dispose(): void {
    if (this.activeSocket && !this.activeSocket.destroyed) {
      this.activeSocket.destroy();
    }
    this.activeSocket = null;
    this.closePendingSockets();
    if (this.server) {
      this.server.close();
      this.server = null;
    }
    this.log('Pipe server closed.');
  }

  private closePendingSockets(): void {
    for (const pending of this.pendingSockets) pending.destroy();
    this.pendingSockets.clear();
  }

  private sendResponse(socket: net.Socket, response: JsonRpcResponse): void {
    if (!socket.destroyed) {
      socket.write(JSON.stringify(response) + '\n');
    }
  }

  private sendRaw(payload: any): void {
    if (this.activeSocket && !this.activeSocket.destroyed) {
      this.activeSocket.write(JSON.stringify(payload) + '\n');
    }
  }
}