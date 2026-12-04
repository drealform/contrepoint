import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { LocateMutationPayload } from '../ipc/types';
import { planEdit } from '../core/editPlan';
import { Range, TextSnapshot } from '../core/text';
import { TargetRangeResolution } from '../core/locator/types';

const source = ['class A {', '    void Keep() { }', '    void Drop() { }', '}'].join('\n');
const doc = () => new TextSnapshot({ text: source, fileName: '/A.cs', languageId: 'csharp' });
const located = (range: Range, extra: Partial<TargetRangeResolution> = {}): TargetRangeResolution =>
  ({ range, source: 'AST', isDegradedSignatureOnly: false, ...extra });
const payload = (extra: Partial<LocateMutationPayload>): LocateMutationPayload =>
  ({ mutationId: 'm1', filePath: '/A.cs', action: 'ReplaceBlock', ...extra });

describe('planEdit: rules shared by every editor', () => {
  it('replaces from column 0 with the code aligned to the target line', () => {
    const plan = planEdit(doc(), payload({ anchor: 'void Drop() { }', expectedReplacement: 'void Drop() { Log(); }' }), located(new Range(2, 4, 2, 19)), 'direct');
    assert.ok(plan.ok);
    assert.deepEqual(plan.editRange, new Range(2, 0, 2, 19));
    assert.equal(plan.text, '    void Drop() { Log(); }');
  });

  it('refuses lines edited since the baseline and points at them', () => {
    const baseline = source.replace('Drop() { }', 'Drop() { old(); }');
    const plan = planEdit(doc(), payload({ anchor: 'void Drop() { }', expectedReplacement: 'x', baselineText: baseline }), located(new Range(2, 4, 2, 19)), 'arm');
    assert.equal(plan.ok, false);
    assert.ok(!plan.ok && plan.stage === 'Drift' && plan.revealRange?.start.line === 2);
  });

  it('applies the edit to the baseline for the next change', () => {
    const plan = planEdit(doc(), payload({ anchor: 'void Drop() { }', expectedReplacement: 'void Gone() { }', baselineText: source }), located(new Range(2, 4, 2, 19)), 'direct');
    assert.ok(plan.ok);
    assert.equal(plan.nextBaselineText, source.replace('Drop', 'Gone'));
  });
});

describe('planEdit: where Arm & Locate and direct apply differ', () => {
  it('direct apply refuses a signature-only location; Arm & Locate takes it', () => {
    const degraded = located(new Range(2, 0, 2, 19), { isDegradedSignatureOnly: true, source: 'SIGNATURE_ONLY' });
    const change = payload({ action: 'ReplaceSymbol', targetSymbol: 'Drop', expectedReplacement: 'void Drop() { }' });
    const direct = planEdit(doc(), change, degraded, 'direct');
    assert.ok(!direct.ok && direct.stage === 'Locator');
    assert.equal(planEdit(doc(), change, degraded, 'arm').ok, true);
  });

  it('a delete writes nothing in direct apply; Arm & Locate keeps the aligned code as expected text', () => {
    const change = payload({ action: 'DeleteBlock', anchor: 'void Drop() { }', expectedReplacement: 'void Drop() { }' });
    const direct = planEdit(doc(), change, located(new Range(2, 4, 2, 19)), 'direct');
    const arm = planEdit(doc(), change, located(new Range(2, 4, 2, 19)), 'arm');
    assert.ok(direct.ok && arm.ok);
    assert.equal(direct.text, '');
    assert.equal(arm.text, '    void Drop() { }');
    assert.deepEqual(direct.editRange, new Range(2, 0, 3, 0));
  });

  it('Arm & Locate leaves a whole-file conflict check to the editor; direct apply checks the baseline', () => {
    const change = payload({ action: 'ReplaceFile', expectedReplacement: 'new', baselineText: 'something else' });
    const whole = located(new Range(0, 0, 3, 1));
    assert.equal(planEdit(doc(), change, whole, 'arm').ok, true);
    const direct = planEdit(doc(), change, whole, 'direct');
    assert.ok(!direct.ok && direct.stage === 'Drift');
  });
});
