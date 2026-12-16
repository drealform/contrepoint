import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { LocateMutationPayload } from '../ipc/types';
import { locateAndPlan } from '../core/locateAndPlan';
import { TextSnapshot } from '../core/text';
import { DirectApplyReasons, isDirectApplyReason } from '../core/applyReasons';

/**
 * An anchor that matches several places: direct apply refuses it, and Arm & Locate takes the first match. It once took
 * it silently, so the user could paste over the wrong `return null;`; now the locate carries a warning with the count.
 */
describe('ambiguous anchor', () => {
  const lines = ['function pick(a, b) {', '    if (!a) {', '        return null;', '    }', '    if (!b) {', '        return null;', '    }', '    return a;', '}'];
  const document = () => new TextSnapshot({ text: lines.join('\n'), fileName: '/pick.ts', languageId: 'typescript' });
  const payload: LocateMutationPayload = {
    mutationId: 'm', filePath: '/pick.ts', action: 'ReplaceBlock', targetSymbol: 'pick.ts', anchor: 'return null;',
    expectedReplacement: 'return undefined;'
  };

  it('Arm & Locate selects the first match and warns with the count', () => {
    const { plan, resolution } = locateAndPlan({ document: document(), payload, mode: 'arm', symbolProviderKnown: false });

    assert.ok(plan.ok, plan.ok ? '' : plan.reason);
    assert.equal(plan.editRange.start.line, 2);
    const warnings = resolution?.warnings ?? [];
    assert.ok(warnings.some((w) => w.includes('matches 2 places') && w.includes('Line 3')), warnings.join(' | '));
  });

  it('a unique anchor carries no such warning', () => {
    const { resolution } = locateAndPlan({ document: document(), payload: { ...payload, anchor: 'return a;' }, mode: 'arm', symbolProviderKnown: false });

    assert.deepEqual((resolution?.warnings ?? []).filter((w) => w.includes('places')), []);
  });

  it('direct apply still refuses it', () => {
    const { plan } = locateAndPlan({ document: document(), payload, mode: 'direct', symbolProviderKnown: false });

    assert.ok(!plan.ok);
    assert.match(plan.ok ? '' : plan.reason, /Ambiguous/);
  });
});

describe('direct apply reasons', () => {
  it('names every direct apply and nothing the user saved', () => {
    for (const reason of Object.values(DirectApplyReasons)) assert.ok(isDirectApplyReason(reason), reason);
    for (const reason of ['Saved', 'File deleted', 'Empty file created', 'File already deleted', undefined, null]) {
      assert.ok(!isDirectApplyReason(reason), String(reason));
    }
  });
});
