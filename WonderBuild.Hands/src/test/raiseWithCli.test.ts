import './setup';
import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import { readMainProcessArgs, runsOnX11 } from '../commands/raiseWithCli';

/** A fake /proc: pid -> [command line, parent pid]. */
function fakeProc(processes: Record<number, [string[], number]>) {
  return (p: string) => {
    const m = /^\/proc\/(\d+)\/(cmdline|stat)$/.exec(p);
    const entry = m ? processes[Number(m[1])] : undefined;
    if (!m || !entry) throw new Error(`ENOENT ${p}`);
    return m[2] === 'cmdline' ? entry[0].join('\0') + '\0' : `${m[1]} (code (main)) S ${entry[1]} 1 1`;
  };
}

test('the main process is the first ancestor without --type=', () => {
  const read = fakeProc({
    300: [['/usr/share/code/code', '--type=utility', '--utility-sub-type=node.mojom.NodeService'], 200],
    200: [['/usr/share/code/code', '--ozone-platform=x11', '--user-data-dir=/tmp/ud'], 1]
  });
  assert.deepEqual(readMainProcessArgs(read, 300), ['/usr/share/code/code', '--ozone-platform=x11', '--user-data-dir=/tmp/ud']);
});

test('no readable /proc gives no main process', () => {
  assert.equal(readMainProcessArgs(() => { throw new Error('ENOENT'); }, 300), null);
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
