import './setup';
import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import { contributedCommandIds, MANAGE_TRUST, RESTRICTED_MESSAGE, startWhenTrusted, TrustApi } from '../restrictedMode';

function fakeApi(trusted: boolean, answer?: string) {
  const registered = new Map<string, () => unknown>();
  const disposed: string[] = [];
  const warnings: string[] = [];
  let grant: (() => void) | undefined;
  let managed = 0;
  const api: TrustApi = {
    isTrusted: () => trusted,
    onDidGrantTrust: (l) => { grant = l; return { dispose: () => { grant = undefined; } }; },
    registerCommand: (id, run) => {
      assert.ok(!registered.has(id), `${id} registered twice`);
      registered.set(id, run);
      return { dispose: () => { registered.delete(id); disposed.push(id); } };
    },
    showWarning: (m) => { warnings.push(m); return Promise.resolve(answer); },
    manageTrust: () => { managed++; }
  };
  return { api, registered, disposed, warnings, grant: () => grant?.(), get managed() { return managed; } };
}

test('a trusted folder starts at once and registers no placeholder', () => {
  const f = fakeApi(true);
  let started = 0;
  startWhenTrusted(['wb.launchBrain'], { push: () => 0 }, () => started++, f.api);
  assert.equal(started, 1);
  assert.equal(f.registered.size, 0);
});

test('in Restricted Mode a command explains why and offers to manage trust', async () => {
  const f = fakeApi(false, MANAGE_TRUST);
  let started = 0;
  startWhenTrusted(['wb.launchBrain', 'wb.focusBrain'], { push: () => 0 }, () => started++, f.api);
  assert.equal(started, 0);
  assert.deepEqual([...f.registered.keys()], ['wb.launchBrain', 'wb.focusBrain']);
  await f.registered.get('wb.launchBrain')!();
  assert.deepEqual(f.warnings, [RESTRICTED_MESSAGE]);
  assert.equal(f.managed, 1);
});

test('trusting the folder removes the placeholders before the real start, once', () => {
  const f = fakeApi(false);
  const order: string[] = [];
  startWhenTrusted(['wb.launchBrain'], { push: () => 0 }, () => {
    order.push(f.registered.size === 0 ? 'start after placeholders went' : 'start with placeholders');
    f.api.registerCommand('wb.launchBrain', () => 0);
  }, f.api);
  f.grant();
  f.grant();
  assert.deepEqual(order, ['start after placeholders went']);
  assert.deepEqual(f.disposed, ['wb.launchBrain']);
});

test('the command ids come from package.json', () => {
  assert.deepEqual(contributedCommandIds({ contributes: { commands: [{ command: 'wb.a' }, { title: 'x' }, { command: 'wb.b' }] } }), ['wb.a', 'wb.b']);
  assert.deepEqual(contributedCommandIds(undefined), []);
});
