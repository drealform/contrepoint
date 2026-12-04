// Re-export all C#-generated models (MutationState, LocateMutationPayload, MutationStatusEventPayload, etc.)
export * from './types.generated';

// JSON-RPC 2.0 Pipe Framing
export interface JsonRpcRequest {
  jsonrpc: string;
  id: string;
  method?: string;
  params?: any;
}

export interface JsonRpcResponse {
  jsonrpc: '2.0';
  id: string;
  result?: any;
  error?: {
    code: number;
    message: string;
    data?: any;
  };
}