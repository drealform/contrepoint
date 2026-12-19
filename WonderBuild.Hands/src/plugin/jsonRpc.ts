import { Duplex } from 'stream';
import { JsonRpcStreamReader } from '../ipc/streamReader';

/** JSON-RPC error codes, as the Hands protocol uses them (docs/editor-protocol.md, Framing). */
export const METHOD_NOT_FOUND = -32601;
export const INVALID_PARAMS = -32602;
export const INTERNAL_ERROR = -32603;

/** Written but not yet taken by the other side: more than this closes the connection. */
const MAX_UNSENT_BYTES = 64 * 1024 * 1024;

/** An error answered with its own code; any other error a handler throws is answered -32603 with its message. */
export class RpcError extends Error {
  constructor(public readonly code: number, message: string) {
    super(message);
  }
}

/** A request's parameter is missing or of the wrong kind (-32602). */
export function invalidParams(name: string): RpcError {
  return new RpcError(INVALID_PARAMS, `Missing or invalid required parameter: '${name}'`);
}

/** Answers one request; undefined is answered as null. */
export type RpcHandler = (params: any) => unknown;

export type Log = (message: string) => void;

interface Pending {
  method: string;
  resolve(result: unknown): void;
  reject(error: Error): void;
  timer: ReturnType<typeof setTimeout>;
}

/**
 * One end of a JSON-RPC 2.0 connection with one JSON object per line (docs/editor-protocol.md, Framing): requests both
 * ways, matched by id, and notifications, interleaved. Lines that are not JSON are logged and skipped; blank lines are
 * ignored. A request is answered without holding up the reading of the next line, since some wait on the user.
 */
export class JsonRpcPeer {
  private readonly reader = new JsonRpcStreamReader();
  private readonly pending = new Map<number, Pending>();
  private readonly closeListeners: (() => void)[] = [];
  private nextId = 1;
  private closed = false;

  /** A notification from the other side. */
  public onNotification: ((method: string, params: any) => void) | undefined;

  /** A request's answer was written (the hello's, say: events may follow it from then on). */
  public onAnswered: ((method: string) => void) | undefined;

  /**
   * Sees each message before anything else: true consumes it. A line that is not a JSON object comes as undefined. The
   * WSL listener reads the app's token with it, and the Windows pipe client the hello's pipe token: nothing else is read
   * before that.
   */
  public gate: ((message: any) => boolean) | undefined;

  constructor(
    private readonly stream: Duplex,
    private readonly handlers: (method: string) => RpcHandler | undefined,
    private readonly log: Log = () => {}
  ) {}

  public get isOpen(): boolean {
    return !this.closed;
  }

  /**
   * The longest line read (64 MiB, as the app's); a longer one closes the connection. The WSL listener lowers it until
   * the app's token has come, since any local program can reach its port.
   */
  public get maxLineLength(): number {
    return this.reader.maxLineLength;
  }

  public set maxLineLength(value: number) {
    this.reader.maxLineLength = value;
  }

  public start(): void {
    this.stream.on('data', (chunk: Buffer | string) => {
      if (this.closed) return;
      let lines: string[];
      try {
        lines = this.reader.append(chunk);
      } catch (err) {
        this.log(`Closed the connection: ${err instanceof Error ? err.message : String(err)}`);
        this.close();
        return;
      }
      for (const line of lines) {
        // A line may close the connection (the WSL token check): what follows it in the chunk is not read.
        if (this.closed) break;
        this.receive(line);
      }
    });
    this.stream.on('error', (err: Error) => {
      this.log(`The connection failed: ${err.message}`);
      this.close();
    });
    this.stream.on('close', () => this.close());
    this.stream.on('end', () => this.close());
  }

  /** Runs once the connection ends (at once when it has ended already). */
  public onClose(listener: () => void): void {
    if (this.closed) listener();
    else this.closeListeners.push(listener);
  }

  /** Sends a notification; dropped once the connection has ended. */
  public notify(method: string, params?: unknown): void {
    this.write(params === undefined ? { jsonrpc: '2.0', method } : { jsonrpc: '2.0', method, params });
  }

  /** Sends a request and waits for its answer; fails on an error answer, a timeout or the end of the connection. */
  public request(method: string, params: unknown, timeoutMs: number): Promise<any> {
    if (this.closed) return Promise.reject(new Error('Not connected.'));
    const id = this.nextId++;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(id);
        reject(new TimeoutError(`No answer to '${method}' within ${timeoutMs / 1000} s.`));
      }, timeoutMs);
      this.pending.set(id, { method, resolve, reject, timer });
      this.write({ jsonrpc: '2.0', id, method, params: params ?? {} });
    });
  }

  /**
   * Sends a last notification, then ends the connection once it is written, or after `timeoutMs` when it is not (the
   * other side stopped reading). Resolves when the connection has ended.
   */
  public notifyAndClose(method: string, params: unknown, timeoutMs: number): Promise<void> {
    if (this.closed) return Promise.resolve();
    return new Promise<void>((resolve) => {
      let done = false;
      const finish = () => {
        if (done) return;
        done = true;
        clearTimeout(timer);
        this.close();
        resolve();
      };
      const timer = setTimeout(finish, timeoutMs);
      try {
        this.stream.write(JSON.stringify({ jsonrpc: '2.0', method, params }) + '\n', () => finish());
      } catch (err) {
        this.log(`Writing to the connection failed: ${String(err)}`);
        finish();
      }
    });
  }

  /** Ends the connection; pending requests fail. */
  public close(): void {
    if (this.closed) return;
    this.closed = true;
    for (const [, p] of this.pending) {
      clearTimeout(p.timer);
      p.reject(new DisconnectedError(`The connection ended before '${p.method}' was answered.`));
    }
    this.pending.clear();
    try {
      this.stream.destroy();
    } catch {
      // Already gone.
    }
    for (const listener of this.closeListeners.splice(0)) {
      try {
        listener();
      } catch (err) {
        this.log(`Handling the end of the connection failed: ${String(err)}`);
      }
    }
  }

  private write(message: object): void {
    if (this.closed) return;
    try {
      this.stream.write(JSON.stringify(message) + '\n');
      // An app that stops reading would otherwise have every event kept in memory.
      if (this.stream.writableLength > MAX_UNSENT_BYTES) {
        this.log(`Closed the connection: the app has not read ${this.stream.writableLength} bytes sent to it.`);
        this.close();
      }
    } catch (err) {
      this.log(`Writing to the connection failed: ${String(err)}`);
      this.close();
    }
  }

  private receive(line: string): void {
    let message: any;
    try {
      message = JSON.parse(line);
    } catch {
      if (this.gate?.(undefined)) return;
      this.log(`Ignored a line that is not JSON (${line.length} characters).`);
      return;
    }
    if (message === null || typeof message !== 'object' || Array.isArray(message)) {
      this.gate?.(undefined);
      return;
    }
    if (this.gate?.(message)) return;

    const hasId = message.id !== undefined && message.id !== null;
    const method = typeof message.method === 'string' ? message.method : undefined;
    if (method === undefined) {
      if (hasId) this.complete(message);
      return;
    }
    if (hasId) {
      void this.answer(message.id, method, message.params);
      return;
    }
    try {
      this.onNotification?.(method, message.params ?? null);
    } catch (err) {
      this.log(`Handling '${method}' failed: ${String(err)}`);
    }
  }

  private complete(message: any): void {
    const id = typeof message.id === 'number' ? message.id : Number(message.id);
    const p = this.pending.get(id);
    if (!p) return;
    this.pending.delete(id);
    clearTimeout(p.timer);
    if (message.error && typeof message.error === 'object') {
      p.reject(new RpcError(Number(message.error.code) || INTERNAL_ERROR, String(message.error.message ?? 'Request failed.')));
    } else {
      p.resolve(message.result ?? null);
    }
  }

  private async answer(id: unknown, method: string, params: unknown): Promise<void> {
    const handler = this.handlers(method);
    let response: object;
    if (!handler) {
      response = { jsonrpc: '2.0', id, error: { code: METHOD_NOT_FOUND, message: `Method not found: ${method}` } };
    } else {
      try {
        const result = await handler(params ?? null);
        response = { jsonrpc: '2.0', id, result: result === undefined ? null : result };
      } catch (err: unknown) {
        const code = err instanceof RpcError ? err.code : INTERNAL_ERROR;
        const text = err instanceof Error ? err.message : String(err);
        if (code === INTERNAL_ERROR) this.log(`'${method}' failed: ${text}`);
        response = { jsonrpc: '2.0', id, error: { code, message: text } };
      }
    }
    // Ended while the handler ran: nothing was written, so nothing was answered.
    if (this.closed) return;
    this.write(response);
    try {
      this.onAnswered?.(method);
    } catch (err) {
      this.log(`After answering '${method}': ${String(err)}`);
    }
  }
}

export class TimeoutError extends Error {}

export class DisconnectedError extends Error {}
