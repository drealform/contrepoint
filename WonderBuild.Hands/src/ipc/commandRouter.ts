import { JsonRpcRequest, JsonRpcResponse } from '../ipc/types';

export type CommandHandler = (params: any) => Promise<any> | any;

export function requireParam<T>(value: T | undefined | null, name: string): T {
  if (
    value === undefined ||
    value === null ||
    (typeof value === 'string' && value.trim() === '') ||
    (Array.isArray(value) && value.length === 0)
  ) {
    const error = new Error(`Missing or invalid required parameter: '${name}'`);
    (error as any).code = -32602; // JSON-RPC 2.0 Invalid params
    throw error;
  }
  return value;
}

export class CommandRouter {
  private readonly handlers = new Map<string, CommandHandler>();

  public register(methodNames: string | string[], handler: CommandHandler): this {
    const names = Array.isArray(methodNames) ? methodNames : [methodNames];
    for (const name of names) {
      this.handlers.set(name, handler);
    }
    return this;
  }

  public async dispatch(req: JsonRpcRequest): Promise<JsonRpcResponse> {
    const method = req.method || '';
    const params = req.params;

    const handler = this.handlers.get(method);
    if (!handler) {
      return {
        jsonrpc: '2.0',
        id: req.id,
        error: { code: -32601, message: `Method not found: ${method}` }
      };
    }

    try {
      const result = await handler(params);
      // A handler with nothing to return answers null; success is never invented on its behalf.
      return { jsonrpc: '2.0', id: req.id, result: result ?? null };
    } catch (err: unknown) {
      const msg = err instanceof Error ? err.message : String(err);
      const code = (err as any)?.code ?? -32603;
      return {
        jsonrpc: '2.0',
        id: req.id,
        error: { code, message: msg }
      };
    }
  }
}