import * as net from 'net';
import { BrainScope, DEFAULT_PIPE_NAME, pipePathFor } from './brainScope';
import { BrainAttachRequest, BrainControlStatus } from './types.generated';

/*
 * The Brain's control pipe (docs/hands-protocol.md, "Control pipe"): a window asks whether a Brain runs and asks it to
 * connect, instead of starting a second one. One JSON-RPC request per connection.
 * INVARIANT: the names and methods match BrainControlProtocol (src/WonderBuild.Contracts/Ipc/BrainControlModels.cs).
 */
export const BRAIN_STATUS_METHOD = 'brain/status';
export const BRAIN_ATTACH_METHOD = 'brain/attach';
export const DEFAULT_CONTROL_PIPE_NAME = `${DEFAULT_PIPE_NAME}.control`;

export type BrainAttachReason = 'startup' | 'command';

/** What the control pipe answered: no Brain, the Brain's status, or an error from a Brain. */
export type BrainControlAnswer =
  | { kind: 'none' }
  | { kind: 'status'; status: BrainControlStatus }
  | { kind: 'error'; message: string };

const DEFAULT_TIMEOUT_MS = 1500;

/** The default profile's Brain has one control pipe whichever bridge pipe it uses; an isolated one has its own. */
export function controlPipeNameFor(scope: Pick<BrainScope, 'isIsolated' | 'pipeName'>): string {
  return scope.isIsolated ? `${scope.pipeName}.control` : DEFAULT_CONTROL_PIPE_NAME;
}

export function controlPipePathFor(scope: Pick<BrainScope, 'isIsolated' | 'pipeName'>, platform: NodeJS.Platform = process.platform): string {
  return pipePathFor(controlPipeNameFor(scope), platform);
}

export function buildAttachRequest(
  pipeName: string,
  workspaceRoot: string | undefined,
  workspaceName: string | undefined,
  reason: BrainAttachReason
): BrainAttachRequest {
  return { pipeName, workspaceRoot: workspaceRoot ?? null, workspaceName: workspaceName ?? null, reason };
}

/** How often a request is retried when the pipe is missing or busy for a moment (the Brain opens instances in turn). */
const RETRY_DELAY_MS = 100;
const RETRY_ATTEMPTS = 3;

/**
 * Sends one request to the Brain's control pipe. Resolves `none` when no Brain listens (or it does not answer in
 * time), so the caller can start one. A pipe that is missing or busy is tried again a few times first.
 */
export async function requestBrainControl(
  pipePath: string,
  method: string,
  params?: unknown,
  timeoutMs: number = DEFAULT_TIMEOUT_MS
): Promise<BrainControlAnswer> {
  for (let attempt = 1; ; attempt++) {
    const { answer, retryable } = await requestOnce(pipePath, method, params, timeoutMs);
    if (!retryable || attempt >= RETRY_ATTEMPTS) return answer;
    await new Promise((resolve) => setTimeout(resolve, RETRY_DELAY_MS));
  }
}

function requestOnce(
  pipePath: string,
  method: string,
  params: unknown,
  timeoutMs: number
): Promise<{ answer: BrainControlAnswer; retryable: boolean }> {
  return new Promise((resolve) => {
    let settled = false;
    let buffer = '';
    const socket = net.connect(pipePath);

    const finish = (answer: BrainControlAnswer, retryable = false) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      socket.destroy();
      resolve({ answer, retryable });
    };

    const timer = setTimeout(() => finish({ kind: 'none' }), timeoutMs);

    socket.setEncoding('utf8');
    socket.once('connect', () => {
      socket.write(JSON.stringify({ jsonrpc: '2.0', id: '1', method, params: params ?? null }) + '\n');
    });
    socket.on('data', (chunk: string) => {
      buffer += chunk;
      const end = buffer.indexOf('\n');
      if (end < 0) return;
      finish(parseControlAnswer(buffer.slice(0, end)));
    });
    socket.once('error', (err: NodeJS.ErrnoException) =>
      finish({ kind: 'none' }, err.code === 'ENOENT' || err.code === 'EBUSY' || err.code === 'EAGAIN'));
    socket.once('close', () => finish({ kind: 'none' }));
  });
}

export function parseControlAnswer(line: string): BrainControlAnswer {
  try {
    const message = JSON.parse(line);
    if (message?.error) return { kind: 'error', message: String(message.error.message ?? 'Unknown error') };
    const result = message?.result;
    if (result && typeof result.connected === 'boolean') {
      return {
        kind: 'status',
        status: { connected: result.connected, connectedPipeName: result.connectedPipeName ?? null, workspaceName: result.workspaceName ?? null }
      };
    }
    return { kind: 'error', message: 'The app answered without a status.' };
  } catch (err: unknown) {
    return { kind: 'error', message: `The app's answer is not JSON: ${err instanceof Error ? err.message : String(err)}` };
  }
}
