import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { isDevVersion, openAppShortcut, staleAppWarning, StaleAppNotice, userSetAppWarning } from '../launcher/appVersionCheck';
import { compareVersions } from '../launcher/appRelease';

describe('stale app warning', () => {
  it('treats empty and placeholder versions as development builds', () => {
    for (const v of ['', '  ', null, undefined, '0.0.0', '0.0.0.0', '0.0.0-dev', '1.2.0-dev', 'dev']) {
      assert.equal(isDevVersion(v), true, String(v));
    }
    assert.equal(isDevVersion('0.9.1'), false);
    assert.equal(isDevVersion('1.0.0'), false);
  });

  it('says nothing when the app runs the extension version and protocol', () => {
    assert.equal(staleAppWarning('0.9.1', 1, { appVersion: '0.9.1', protocolVersion: 1, appPid: 7 }), null);
  });

  it('orders pre-releases as semantic versions, as the C# side does', () => {
    assert.ok(compareVersions('1.0.1-rc.2', '1.0.1-rc.10') < 0);
    assert.ok(compareVersions('1.0.1-rc.1', '1.0.1') < 0);
    assert.ok(compareVersions('1.0.1-1', '1.0.1-alpha') < 0);
    assert.ok(compareVersions('1.0.1-rc', '1.0.1-rc.1') < 0);
    assert.equal(compareVersions('1.0.1+abc', '1.0.1'), 0);
  });

  it('warns about an app set by path only when its protocol differs', () => {
    assert.equal(userSetAppWarning(1, { appVersion: '0.9.0', protocolVersion: 1 }), null);
    assert.equal(userSetAppWarning(1, null), null);
    assert.match(userSetAppWarning(2, { appVersion: '1.0.1', protocolVersion: 1 }) ?? '', /protocol 1, this extension 2/);
  });

  it('leaves a newer app alone, unless its protocol differs', () => {
    // Reopening would start this extension's older app: a downgrade.
    assert.equal(staleAppWarning('1.0.1', 1, { appVersion: '1.0.2', protocolVersion: 1 }), null);
    assert.equal(staleAppWarning('1.0.1', 1, { appVersion: '1.0.1+abc', protocolVersion: 1 }), null);
    assert.match(staleAppWarning('1.0.1', 1, { appVersion: '1.0.2', protocolVersion: 2 }, 'Ctrl+Alt+D') ?? '', /some features may not work/);
    // A pre-release is older than its release.
    assert.notEqual(staleAppWarning('1.0.1', 1, { appVersion: '1.0.1-rc.1', protocolVersion: 1 }), null);
  });

  it('names both versions when they differ', () => {
    assert.equal(
      staleAppWarning('0.9.2', 1, { appVersion: '0.9.1', protocolVersion: 1 }, 'Ctrl+Alt+D'),
      'Contrepoint 0.9.2 is installed, but the running app is 0.9.1. Close the app and open it again (Ctrl+Alt+D) to use 0.9.2.');
  });

  it('calls an app that sent no version an older version', () => {
    assert.equal(
      staleAppWarning('0.9.2', 1, null, 'Ctrl+Alt+D'),
      'Contrepoint 0.9.2 is installed, but the running app is an older version. Close the app and open it again (Ctrl+Alt+D) to use 0.9.2.');
  });

  it('warns more strongly when the protocols differ', () => {
    const message = staleAppWarning('0.9.2', 2, { appVersion: '0.9.1', protocolVersion: 1 }, 'Ctrl+Alt+D');
    assert.match(message!, /running app is 0\.9\.1, and some features may not work until you reopen it\./);
  });

  it('never warns about development builds on either side', () => {
    assert.equal(staleAppWarning('', 1, null), null);
    assert.equal(staleAppWarning('0.0.0', 1, { appVersion: '0.9.1', protocolVersion: 1 }), null);
    assert.equal(staleAppWarning('0.9.2', 1, { appVersion: '', protocolVersion: 1 }), null);
    assert.equal(staleAppWarning('0.9.2', 1, { appVersion: '0.0.0', protocolVersion: 2 }), null);
  });

  it('names the shortcut as each system binds it', () => {
    assert.equal(openAppShortcut('win32'), 'Ctrl+Alt+D');
    assert.equal(openAppShortcut('darwin'), 'Cmd+Alt+D');
    assert.equal(openAppShortcut('linux'), 'Ctrl+Shift+Alt+D');
  });

  it('shows the warning once per connection', () => {
    const shown: string[] = [];
    const notice = new StaleAppNotice(() => '0.9.2', 1, (message) => shown.push(message));

    notice.connected();
    notice.appDescribed({ appVersion: '0.9.1', protocolVersion: 1 });
    notice.appDescribed({ appVersion: '0.9.1', protocolVersion: 1 });
    assert.equal(shown.length, 1);

    notice.connected();
    notice.appDescribed({ appVersion: '0.9.2', protocolVersion: 1 });
    assert.equal(shown.length, 1, 'the reopened app runs the extension version');

    notice.connected();
    notice.appDescribed(null);
    assert.equal(shown.length, 2);
  });

  it('hands the app (and its process) to the warning', () => {
    let heard: unknown;
    const notice = new StaleAppNotice(() => '0.9.2', 1, (_message, app) => { heard = app; });
    notice.appDescribed({ appVersion: '0.9.1', protocolVersion: 1, appPid: 4242 });
    assert.deepEqual(heard, { appVersion: '0.9.1', protocolVersion: 1, appPid: 4242 });
  });
});
