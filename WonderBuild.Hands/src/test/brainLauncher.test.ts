import './setup';
import { describe, it, beforeEach, afterEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as os from 'os';
import * as path from 'path';
import fs = require('fs');
import { findBrainTerminal, runsInTerminal, showBrainTerminal, GODOT_BRAIN_ARG, hasBrainEverConnected, waitForProcessExit, isGodotHost, buildBrainSpawnEnv, markBrainConnected, resolveAutomationEnv, resolveBrainLaunch, resolveBrainPath, resolveGodotLaunch, usesUserSetApp } from '../launcher/brainlauncher';

describe('the terminal after the extension restarted', () => {
  it('is found again by its program, so a saved change still gives it the keyboard', () => {
    const closing: ((terminal: unknown) => void)[] = [];
    const window = require('vscode').window;
    const before = window.onDidCloseTerminal;
    window.onDidCloseTerminal = (listener: (terminal: unknown) => void) => { closing.push(listener); return { dispose: () => {} }; };
    try {
      const shown: unknown[] = [];
      const terminal = (shellPath: string | undefined, exitStatus?: object) =>
        ({ creationOptions: { name: 'Contrepoint', shellPath }, exitStatus, show: (preserveFocus: unknown) => shown.push(preserveFocus) }) as any;
      const app = terminal(path.join(os.tmpdir(), 'Contrepoint.Terminal'));

      findBrainTerminal(() => {}, [terminal(undefined), terminal('pwsh.exe'), terminal(path.join(os.tmpdir(), 'Contrepoint.Terminal'), { code: 0 })]);
      assert.equal(runsInTerminal(), false);

      findBrainTerminal(() => {}, [terminal('pwsh.exe'), app]);
      assert.equal(runsInTerminal(), true);
      assert.equal(showBrainTerminal(), true);
      assert.deepEqual(shown, [false]);

      closing.forEach((close) => close(app));
      assert.equal(runsInTerminal(), false);
    } finally {
      window.onDidCloseTerminal = before;
    }
  });
});

describe('resolveBrainPath debug marker', () => {
  let extDir: string;
  let exePath: string;
  const noop = () => {};
  const context = () => ({ extensionPath: extDir }) as any;

  beforeEach(() => {
    extDir = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-ext-'));
    exePath = path.join(extDir, 'debug-brain.exe');
  });

  afterEach(() => {
    fs.rmSync(extDir, { recursive: true, force: true });
  });

  it('returns the exe recorded in brain-debug-path.txt when it exists', () => {
    fs.writeFileSync(exePath, '');
    fs.writeFileSync(path.join(extDir, 'brain-debug-path.txt'), `${exePath}\r\n`);

    assert.equal(resolveBrainPath(context(), noop), exePath);
  });

  it('ignores a stale marker and logs it', () => {
    fs.writeFileSync(path.join(extDir, 'brain-debug-path.txt'), exePath);
    const logs: string[] = [];

    assert.equal(resolveBrainPath(context(), m => logs.push(m)), null);
    assert.ok(logs.some(m => m.includes('no longer exists')));
  });

  it('prefers the packaged bin exe over the marker', () => {
    fs.mkdirSync(path.join(extDir, 'bin'));
    const prod = path.join(extDir, 'bin', 'Contrepoint.Wpf.exe');
    fs.writeFileSync(prod, '');
    fs.writeFileSync(exePath, '');
    fs.writeFileSync(path.join(extDir, 'brain-debug-path.txt'), exePath);

    assert.equal(resolveBrainPath(context(), noop), prod);
  });
});

describe('resolveBrainLaunch Godot host', () => {
  let root: string;
  let extDir: string;
  let project: string;
  let editor: string;
  const noop = () => {};
  const context = () => ({ extensionPath: extDir }) as any;
  const source = (settings: Record<string, string>, env: NodeJS.ProcessEnv = {}) =>
    ({ get: (key: string) => settings[key], env });

  beforeEach(() => {
    // A repo layout: <root>/WonderBuild.Hands (the development extension) next to <root>/src/WonderBuild.Brain.Godot.
    root = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-repo-'));
    extDir = path.join(root, 'WonderBuild.Hands');
    project = path.join(root, 'src', 'WonderBuild.Brain.Godot');
    fs.mkdirSync(extDir, { recursive: true });
    fs.mkdirSync(project, { recursive: true });
    fs.writeFileSync(path.join(project, 'project.godot'), '');
    editor = path.join(root, 'Godot_v4.8-stable_mono_win64.exe');
    fs.writeFileSync(editor, '');
  });

  afterEach(() => {
    fs.rmSync(root, { recursive: true, force: true });
  });

  it('starts the WPF Brain unless appKind is godot (Windows)', { skip: process.platform !== 'win32' }, () => {
    assert.equal(resolveBrainLaunch(context(), noop, source({}, { GODOT: editor })), null);
  });

  it('starts the Godot Brain without appKind off Windows, where WPF does not run', { skip: process.platform === 'win32' }, () => {
    const launch = resolveBrainLaunch(context(), noop, source({}, { GODOT: editor }));

    assert.deepEqual(launch, { host: 'godot', exe: editor, args: ['--path', project, '--', GODOT_BRAIN_ARG], cwd: project });
  });

  it('runs the project from source with the editor from the GODOT environment variable', () => {
    const launch = resolveBrainLaunch(context(), noop, source({ appKind: 'godot' }, { GODOT: editor }));

    assert.deepEqual(launch, { host: 'godot', exe: editor, args: ['--path', project, '--', GODOT_BRAIN_ARG], cwd: project });
  });

  it('prefers wb.godotEditorPath over GODOT, and the project recorded by the installer', () => {
    const other = path.join(root, 'other', 'WonderBuild.Brain.Godot');
    fs.mkdirSync(other, { recursive: true });
    fs.writeFileSync(path.join(other, 'project.godot'), '');
    fs.writeFileSync(path.join(extDir, 'godot-project-path.txt'), `${other}\r\n`);

    const launch = resolveBrainLaunch(context(), noop,
      source({ appKind: 'godot', godotEditorPath: editor }, { GODOT: path.join(root, 'missing.exe') }));

    assert.equal(launch?.exe, editor);
    assert.deepEqual(launch?.args, ['--path', other, '--', GODOT_BRAIN_ARG]);
  });

  it('uses a configured exported exe first, and the repo export when there is no editor', () => {
    const exported = path.join(root, 'artifacts', 'godot', 'Contrepoint.Godot.exe');
    fs.mkdirSync(path.dirname(exported), { recursive: true });
    fs.writeFileSync(exported, '');

    const configured = resolveBrainLaunch(context(), noop,
      source({ appKind: 'godot', godotAppExecutablePath: exported }, { GODOT: editor }));
    assert.deepEqual(configured, { host: 'godot', exe: exported, args: ['--', GODOT_BRAIN_ARG], cwd: path.dirname(exported) });

    const logs: string[] = [];
    // The repo export is found by the program name the system runs; this test made the Windows one.
    const fallback = resolveGodotLaunch(context(), m => logs.push(m), source({ appKind: 'godot' }), 'win32', 'x64');
    assert.equal(fallback?.exe, exported);
    assert.ok(logs.some(m => m.includes('GODOT')));
  });

  it('gives a user install without a source checkout no hint about a Godot editor or project', () => {
    fs.rmSync(project, { recursive: true, force: true });
    const logs: string[] = [];

    assert.equal(resolveGodotLaunch(context(), m => logs.push(m), source({ appKind: 'godot' }), 'win32', 'x64'), null);
    // A Godot developer has the GODOT variable set for their own work.
    assert.equal(resolveGodotLaunch(context(), m => logs.push(m), source({ appKind: 'godot' }, { GODOT: editor }), 'win32', 'x64'), null);

    assert.deepEqual(logs, []);
  });

  it('finds the repo export by the program name this system runs', () => {
    const folder = path.join(root, 'artifacts', 'godot');
    fs.mkdirSync(folder, { recursive: true });
    fs.writeFileSync(path.join(folder, 'Contrepoint.Godot.exe'), '');
    const linux = path.join(folder, 'Contrepoint.Godot.x86_64');
    fs.writeFileSync(linux, '');
    const macos = path.join(folder, 'Contrepoint.app', 'Contents', 'MacOS', 'Contrepoint');
    fs.mkdirSync(path.dirname(macos), { recursive: true });
    fs.writeFileSync(macos, '');

    const noEditor = source({ appKind: 'godot' });
    assert.equal(resolveGodotLaunch(context(), noop, noEditor, 'win32', 'x64')?.exe, path.join(folder, 'Contrepoint.Godot.exe'));
    assert.equal(resolveGodotLaunch(context(), noop, noEditor, 'linux', 'x64')?.exe, linux);
    assert.equal(resolveGodotLaunch(context(), noop, noEditor, 'darwin', 'x64')?.exe, macos);
  });

  it('uses the Godot app off Windows, where the WPF app does not exist, whatever wb.appKind says', () => {
    const wpf = { get: (key: string) => (key === 'appKind' ? 'wpf' : undefined), env: {} };
    assert.equal(isGodotHost(wpf, 'win32'), false);
    assert.equal(isGodotHost(wpf, 'linux'), true);
    assert.equal(isGodotHost(wpf, 'darwin'), true);
  });

  it('knows when the user names the app to start, for the app kind in use', () => {
    const with_ = (values: Record<string, string>) => ({ get: (key: string) => values[key], env: {} });
    assert.equal(usesUserSetApp(with_({}), 'win32'), false);
    assert.equal(usesUserSetApp(with_({ appExecutablePath: 'C:\\app\\Contrepoint.Wpf.exe' }), 'win32'), true);
    // The Windows app's path says nothing about the cross-platform app.
    assert.equal(usesUserSetApp(with_({ appKind: 'godot', appExecutablePath: 'C:\\app\\Contrepoint.Wpf.exe' }), 'win32'), false);
    assert.equal(usesUserSetApp(with_({ appKind: 'godot', godotAppExecutablePath: '/opt/c/Contrepoint.Godot' }), 'win32'), true);
    assert.equal(usesUserSetApp(with_({ godotEditorPath: '/opt/godot' }), 'linux'), true);
    assert.equal(usesUserSetApp(with_({ appExecutablePath: '  ' }), 'win32'), false);
  });

  it('starts the terminal beside the app set by path, else the repo build, on every system', () => {
    const name = process.platform === 'win32' ? 'Contrepoint.Terminal.exe' : 'Contrepoint.Terminal';
    assert.equal(resolveBrainLaunch(context(), noop, source({ appKind: 'terminal' }, { GODOT: editor })), null);

    const built = path.join(root, 'src', 'WonderBuild.Brain.Terminal', 'bin', 'Debug', name);
    const beside = path.join(root, 'own', name);
    for (const file of [built, beside]) {
      fs.mkdirSync(path.dirname(file), { recursive: true });
      fs.writeFileSync(file, '');
    }
    assert.deepEqual(resolveBrainLaunch(context(), noop, source({ appKind: 'terminal' })), { host: 'terminal', exe: built, args: [], cwd: path.dirname(built) });
    const app = path.join(root, 'own', 'Contrepoint.Wpf.exe');
    assert.equal(resolveBrainLaunch(context(), noop, source({ appKind: 'terminal', appExecutablePath: app }))?.exe, beside);
  });

  it('finds nothing without an editor or an export', () => {
    assert.equal(resolveBrainLaunch(context(), noop, source({ appKind: 'godot' })), null);
  });

  it('buildBrainSpawnEnv strips ELECTRON_RUN_AS_NODE while preserving other vars and extras', () => {
    const env = buildBrainSpawnEnv(
      { PATH: 'C:\\Windows', ELECTRON_RUN_AS_NODE: '1' },
      { WB_HOST_PID: '1234', WB_WORKSPACE_NAME: 'WonderBuild' }
    );

    assert.equal(env.ELECTRON_RUN_AS_NODE, undefined);
    assert.equal(env.PATH, 'C:\\Windows');
    assert.equal(env.WB_HOST_PID, '1234');
    assert.equal(env.WB_WORKSPACE_NAME, 'WonderBuild');
  });
});

describe('resolveAutomationEnv', () => {
  type Scopes = { globalValue?: unknown; workspaceValue?: unknown };
  const config = (set: Record<string, Scopes>) => ({
    get: <T>(key: string) => (set[key]?.workspaceValue ?? set[key]?.globalValue) as T | undefined,
    inspect: <T>(key: string) => set[key] as { globalValue?: T } | undefined
  });
  const switches = { automationPipe: { workspaceValue: 'pipe-1' }, automationAgentPath: { workspaceValue: 'C:\agent.dll' } };

  it('ignores the switches a workspace sets unless the user settings allow the agent', () => {
    const logged: string[] = [];
    assert.deepEqual(resolveAutomationEnv(config(switches), (m) => logged.push(m)), {});
    assert.match(logged.join('\n'), /wb\.allowAutomationAgent/);
  });

  it('ignores an opt-in that only a workspace sets', () => {
    const c = config({ ...switches, allowAutomationAgent: { workspaceValue: true } });
    assert.deepEqual(resolveAutomationEnv(c, () => {}), {});
  });

  it('forwards the switches when the user settings allow the agent', () => {
    const c = config({ ...switches, allowAutomationAgent: { globalValue: true } });
    assert.deepEqual(resolveAutomationEnv(c, () => {}), { WB_AUTOMATION_PIPE: 'pipe-1', WB_AUTOMATION_AGENT: 'C:\agent.dll' });
  });

  it('sends nothing and logs nothing when no switch is set', () => {
    const logged: string[] = [];
    assert.deepEqual(resolveAutomationEnv(config({ allowAutomationAgent: { globalValue: true } }), (m) => logged.push(m)), {});
    assert.deepEqual(logged, []);
  });

  it('markBrainConnected records that a Brain connected to this window', () => {
    markBrainConnected();
    assert.equal(hasBrainEverConnected(), true);
  });
});

describe('waitForProcessExit', () => {
  it('returns at once without a process to wait for', async () => {
    assert.equal(await waitForProcessExit(undefined, 1000, () => true), true);
  });

  it('waits until the process has exited', async () => {
    let checks = 0;
    assert.equal(await waitForProcessExit(1234, 30_000, () => ++checks < 3), true);
    assert.equal(checks, 3);
  });

  it('gives up after the timeout while the process still runs', async () => {
    assert.equal(await waitForProcessExit(1234, 60, () => true), false);
  });
});
