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

export class NamedPipeServer {
  private server: net.Server | null = null;
  private activeSocket: net.Socket | null = null;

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

  private createServer(): void {
    this.server = net.createServer((socket: net.Socket) => {
      this.log('Brain connected via Named Pipe!');
      // The newest Brain wins: an older connection would otherwise keep running commands while no longer getting
      // notifications. Its own close handler leaves the new socket alone (it only clears itself).
      const previous = this.activeSocket;
      if (previous && previous !== socket && !previous.destroyed) {
        this.log('Closing the previous Brain connection: a new one replaced it.');
        previous.destroy();
      }
      this.activeSocket = socket;
      this.onConnected?.();

      const streamReader = new JsonRpcStreamReader();

      const cleanup = () => {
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

      socket.on('data', async (chunk: Buffer | string) => {
        const rawMessages = streamReader.append(chunk);

        for (const message of rawMessages) {
          try {
            const req: JsonRpcRequest = JSON.parse(message);
            const method = req.method || 'unknown';
            this.log(`Received command: ${method} (id: ${req.id})`);

            const res = await this.router.dispatch(req);
            this.sendResponse(socket, res);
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
    if (this.server) {
      this.server.close();
      this.server = null;
    }
    this.log('Pipe server closed.');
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