import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';

import { CommandRouter, requireParam } from '../ipc/commandRouter';

describe('commandRouter (IPC Dispatch & JSON-RPC 2.0)', () => {
  it('dispatches both canonical and legacy alias method names to the same handler', async () => {
    const router = new CommandRouter();
    let invocations = 0;

    router.register(['editor/replaceSelection', 'REPLACE_SELECTION'], (params) => {
      invocations++;
      return { replaced: params?.text };
    });

    // 1. Canonical invocation
    const canonicalRes = await router.dispatch({
      jsonrpc: '2.0',
      id: 'req-1',
      method: 'editor/replaceSelection',
      params: { text: 'codeA' }
    });

    assert.equal(canonicalRes.error, undefined);
    assert.deepEqual(canonicalRes.result, { replaced: 'codeA' });

    // 2. The alias method name reaches the same handler
    const aliasRes = await router.dispatch({
      jsonrpc: '2.0',
      id: 'req-2',
      method: 'REPLACE_SELECTION',
      params: { text: 'codeB' }
    });

    assert.equal(aliasRes.error, undefined);
    assert.deepEqual(aliasRes.result, { replaced: 'codeB' });
    assert.equal(invocations, 2);
  });

  it('catches missing or empty required parameters and returns code -32602', async () => {
    const router = new CommandRouter();

    router.register('test/targetAction', (params) => {
      const target = requireParam(params?.target, 'target');
      return { ok: target };
    });

    // Pass an empty string
    const resEmpty = await router.dispatch({
      jsonrpc: '2.0',
      id: 'req-err-1',
      method: 'test/targetAction',
      params: { target: '   ' }
    });

    assert.ok(resEmpty.error);
    assert.equal(resEmpty.error.code, -32602);

    // Pass null/undefined
    const resNull = await router.dispatch({
      jsonrpc: '2.0',
      id: 'req-err-2',
      method: 'test/targetAction',
      params: {}
    });

    assert.ok(resNull.error);
    assert.equal(resNull.error.code, -32602);
  });

  it('answers -32601 for an unregistered method and for the retired "action"/"payload" frame', async () => {
    const router = new CommandRouter();
    router.register('REPLACE_SELECTION', () => ({ replaced: true }));

    const requests = [
      { jsonrpc: '2.0', id: 'req-404', method: 'nonExistentAction', params: {} },
      { jsonrpc: '2.0', id: 'req-3', action: 'REPLACE_SELECTION', payload: {} }
    ];
    for (const request of requests) {
      const res = await router.dispatch(request as any);
      assert.equal(res.error?.code, -32601, request.id);
    }
  });
});
