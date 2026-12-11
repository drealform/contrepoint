import './setup';
import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import { ProcReader, readMainProcessArgs, runsOnX11 } from '../commands/raiseWithCli';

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
  assert.deepEqual(readMainProcessArgs(proc, 400, null), ['/usr/share/code/code', '--ozone-platform=x11', '--user-data-dir=/tmp/ud']);
});

test('a broken chain falls back to the one process of this program without --type=', () => {
  const proc = fakeProc({
    5: [['/usr/share/code/code', '--type=utility'], 0, '/usr/share/code/code'],
    200: [['/usr/share/code/code', '--ozone-platform=x11'], 1, '/usr/share/code/code'],
    300: [['/usr/share/code/code', '--type=renderer'], 200, '/usr/share/code/code'],
    900: [['/usr/bin/bash'], 1, '/usr/bin/bash']
  });
  assert.deepEqual(readMainProcessArgs(proc, 5, '/usr/share/code/code'), ['/usr/share/code/code', '--ozone-platform=x11']);
});

test('two VS Code main processes that disagree on X11 give no answer', () => {
  const proc = fakeProc({
    200: [['/usr/share/code/code', '--ozone-platform=x11'], 1, '/usr/share/code/code'],
    210: [['/usr/share/code/code'], 1, '/usr/share/code/code']
  });
  assert.equal(readMainProcessArgs(proc, 0, '/usr/share/code/code'), null);
});

test('no readable /proc gives no main process', () => {
  assert.equal(readMainProcessArgs(fakeProc({}), 300, null), null);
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
