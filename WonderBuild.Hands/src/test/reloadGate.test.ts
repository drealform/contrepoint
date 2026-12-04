import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { createConfiguredRouter } from '../commands/dispatcher';
import { stubSettings } from './stubs';

describe('window/reload gate', () => {
  const withAutomationPipe = (pipe: string) => stubSettings({ automationPipe: pipe });

  it('is not available in a normal window', async () => {
    withAutomationPipe('');
    const res = await createConfiguredRouter().dispatch({ jsonrpc: '2.0', id: '1', method: 'window/reload', params: { discardUnsaved: true } });
    assert.ok(res.error, 'a normal window must not accept a reload that can discard unsaved edits');
  });

  it('is available in a window set up for automation', async () => {
    withAutomationPipe('WonderBuildAutomation');
    const router = createConfiguredRouter() as any;
    assert.ok(router.handlers.has('window/reload'));
  });
});
