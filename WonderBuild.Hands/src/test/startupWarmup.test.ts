import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { shouldWarmUpOnStartup } from '../startupWarmup';

describe('startup warm-up decision', () => {
  it('by default warms only workspaces where the Brain has connected before', () => {
    assert.equal(shouldWarmUpOnStartup('auto', true, true), true);
    assert.equal(shouldWarmUpOnStartup('auto', false, true), false);
    assert.equal(shouldWarmUpOnStartup(undefined, true, true), true, 'an unset or unknown value behaves as auto');
    assert.equal(shouldWarmUpOnStartup('bogus', false, true), false);
  });

  it('lets the setting force it on or off', () => {
    assert.equal(shouldWarmUpOnStartup('always', false, true), true);
    assert.equal(shouldWarmUpOnStartup('never', true, true), false);
  });

  it('never warms a window without a workspace folder', () => {
    assert.equal(shouldWarmUpOnStartup('always', true, false), false);
  });
});
