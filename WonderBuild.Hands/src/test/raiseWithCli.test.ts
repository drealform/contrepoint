import './setup';
import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import {
  cliTimeoutFor, DEFAULT_CLI_TIMEOUT_MS, GroupProcessRunner, MIN_CLI_TIMEOUT_MS, ProcReader, raiseTarget, readMainProcesses, runsOnX11,
  runWithGroupTimeout, sharedUserDataDir
} from '../commands/raiseWithCli';
import { EventEmitter } from 'events';
import type { ChildProcess } from 'child_process';

/** A fake /proc: pid -> [command line, parent pid, program]. */
function fakeProc(processes: Record<number, [string[], number, string?]>): ProcReader {
  return {
    cmdline: (pid) => processes[pid]?.[0] ?? null,
    parent: (pid) => processes[pid]?.[1] ?? null,
    pids: () => Object.keys(processes).map(Number),
    exe: (pid) => processes[pid]?.[2] ?? null
  };
}

test('the main process is the first ancestor without --type=, through zygote helpers', () => {
  const proc = fakeProc({
    400: [['/usr/share/code/code', '--type=utility', '--utility-sub-type=node.mojom.NodeService'], 300],
    300: [['/usr/share/code/code', '--type=zygote'], 250],
    250: [['/usr/share/code/code', '--type=zygote', '--no-zygote-sandbox'], 200],
    200: [['/usr/share/code/code', '--ozone-platform=x11', '--user-data-dir=/tmp/ud'], 1]
  });
  assert.deepEqual(readMainProcesses(proc, 400, null), [['/usr/share/code/code', '--ozone-platform=x11', '--user-data-dir=/tmp/ud']]);
});

test('a broken chain falls back to the processes of this program without --type=', () => {
  const proc = fakeProc({
    5: [['/usr/share/code/code', '--type=utility'], 0, '/usr/share/code/code'],
    200: [['/usr/share/code/code', '--ozone-platform=x11'], 1, '/usr/share/code/code'],
    300: [['/usr/share/code/code', '--type=renderer'], 200, '/usr/share/code/code'],
    900: [['/usr/bin/bash'], 1, '/usr/bin/bash']
  });
  assert.deepEqual(readMainProcesses(proc, 5, '/usr/share/code/code'), [['/usr/share/code/code', '--ozone-platform=x11']]);
});

test('a broken chain with two VS Code instances gives both as candidates', () => {
  const proc = fakeProc({
    200: [['/usr/share/code/code', '--ozone-platform=x11'], 1, '/usr/share/code/code'],
    210: [['/usr/share/code/code'], 1, '/usr/share/code/code']
  });
  assert.equal(readMainProcesses(proc, 0, '/usr/share/code/code').length, 2);
});

test('no readable /proc gives no main process', () => {
  assert.deepEqual(readMainProcesses(fakeProc({}), 300, null), []);
});

test('VS Code runs on X11 only with --ozone-platform=x11, its hint, or the environment hint', () => {
  assert.equal(runsOnX11(['code', '--ozone-platform=x11'], {}), true);
  assert.equal(runsOnX11(['code', '--ozone-platform-hint=x11'], {}), true);
  assert.equal(runsOnX11(['code', '--ozone-platform', 'x11'], {}), true);
  assert.equal(runsOnX11(['code', '--ozone-platform=wayland'], {}), false);
  assert.equal(runsOnX11(['code'], {}), false);
  assert.equal(runsOnX11(['code'], { ELECTRON_OZONE_PLATFORM_HINT: 'x11' }), true);
  assert.equal(runsOnX11(null, {}), false);
});

test('the command line wins over the environment hint', () => {
  assert.equal(runsOnX11(['code', '--ozone-platform=wayland'], { ELECTRON_OZONE_PLATFORM_HINT: 'x11' }), false);
});

test('the user data dir is the one all candidates share, in either spelling', () => {
  assert.equal(sharedUserDataDir([['code', '--user-data-dir=/tmp/ud']]), '/tmp/ud');
  assert.equal(sharedUserDataDir([['code', '--user-data-dir', '/tmp/ud'], ['code', '--user-data-dir=/tmp/ud']]), '/tmp/ud');
  assert.equal(sharedUserDataDir([['code', '--ozone-platform=x11'], ['code']]), undefined);
});

test('two X11 instances with different user data dirs give no user data dir', () => {
  assert.equal(sharedUserDataDir([['code', '--ozone-platform=x11', '--user-data-dir=/a'], ['code', '--ozone-platform=x11', '--user-data-dir=/b']]), null);
  assert.equal(sharedUserDataDir([['code', '--ozone-platform=x11'], ['code', '--ozone-platform=x11', '--user-data-dir=/b']]), null);
  assert.equal(sharedUserDataDir([]), null);
});

const file = (fsPath: string) => ({ scheme: 'file', fsPath });

test('code -r addresses a saved workspace file or a single folder', () => {
  assert.equal(raiseTarget(file('/w/app.code-workspace'), [{ uri: file('/w/a') }, { uri: file('/w/b') }]), '/w/app.code-workspace');
  assert.equal(raiseTarget(undefined, [{ uri: file('/w/a') }]), '/w/a');
});

test('an untitled multi-root workspace, an empty window or a remote folder gives no target', () => {
  assert.equal(raiseTarget({ scheme: 'untitled', fsPath: '/u/Untitled-1' }, [{ uri: file('/w/a') }, { uri: file('/w/b') }]), null);
  assert.equal(raiseTarget({ scheme: 'untitled', fsPath: '/u/Untitled-1' }, [{ uri: file('/w/a') }]), null);
  assert.equal(raiseTarget(undefined, [{ uri: file('/w/a') }, { uri: file('/w/b') }]), null);
  assert.equal(raiseTarget(undefined, undefined), null);
  assert.equal(raiseTarget(undefined, []), null);
  assert.equal(raiseTarget(undefined, [{ uri: { scheme: 'vscode-remote', fsPath: '/w/a' } }]), null);
});

test('the command-line raise ends before the app stops waiting', () => {
  assert.equal(cliTimeoutFor(5000), 4500);
  assert.equal(cliTimeoutFor(undefined), DEFAULT_CLI_TIMEOUT_MS);
  assert.equal(cliTimeoutFor(60000), 10000);
});

test('a deadline too short for the command line skips the raise', () => {
  assert.equal(cliTimeoutFor(2000), 1500);
  assert.equal(cliTimeoutFor(MIN_CLI_TIMEOUT_MS + 499), null);
  assert.equal(cliTimeoutFor(1), null);
});

/** A child that never exits unless told to, and the runner's record of how it was started and ended. */
function fakeRunner(): { runner: GroupProcessRunner; child: EventEmitter & { pid: number; killed: string[] }; started: boolean[]; groups: number[] } {
  const child = Object.assign(new EventEmitter(), { pid: 4242, killed: [] as string[] });
  (child as unknown as { kill(signal: string): void }).kill = (signal: string) => { child.killed.push(signal); };
  const started: boolean[] = [];
  const groups: number[] = [];
  const runner: GroupProcessRunner = {
    spawn: (_file, _args, detached) => { started.push(detached); return child as unknown as ChildProcess; },
    killGroup: (pid) => { groups.push(pid); }
  };
  return { runner, child, started, groups };
}

test('on Linux a command that outlives its timeout is ended with its whole process group', async () => {
  const { runner, child, started, groups } = fakeRunner();
  const failure = await runWithGroupTimeout('code', ['-r', '/w'], 20, runner, 'linux');
  assert.deepEqual(started, [true]);
  assert.deepEqual(groups, [4242]);
  assert.deepEqual(child.killed, []);
  assert.match(failure ?? '', /timed out/);
});

test('on Windows the command is not detached and the timeout ends it alone', async () => {
  const { runner, child, started, groups } = fakeRunner();
  await runWithGroupTimeout('code.cmd', ['-r', 'C:/w'], 20, runner, 'win32');
  assert.deepEqual(started, [false]);
  assert.deepEqual(groups, []);
  assert.deepEqual(child.killed, ['SIGKILL']);
});

test('a command that exits in time reports its exit code, and is not killed', async () => {
  const ok = fakeRunner();
  const done = runWithGroupTimeout('code', ['-r', '/w'], 1000, ok.runner, 'linux');
  ok.child.emit('exit', 0, null);
  assert.equal(await done, null);
  assert.deepEqual(ok.groups, []);

  const bad = fakeRunner();
  const failed = runWithGroupTimeout('code', ['-r', '/w'], 1000, bad.runner, 'linux');
  bad.child.emit('exit', 2, null);
  assert.equal(await failed, 'exited with code 2');
});
