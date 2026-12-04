import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { OutlineCache, mapWithConcurrency } from '../commands/symbolCache';

function makeCache(stamps: Map<string, { mtime: number; size: number }>) {
  return new OutlineCache<string>(async (p) => {
    const s = stamps.get(p);
    if (!s) {
      throw new Error('missing');
    }
    return s;
  });
}

describe('OutlineCache', () => {
  it('serves unchanged files from cache and rebuilds when mtime or size changes', async () => {
    const stamps = new Map([['a', { mtime: 1, size: 10 }]]);
    const cache = makeCache(stamps);
    let builds = 0;
    const build = async () => ({ value: `v${++builds}`, cacheable: true });

    assert.equal(await cache.getOrBuild('a', build), 'v1');
    assert.equal(await cache.getOrBuild('a', build), 'v1');

    stamps.set('a', { mtime: 2, size: 10 });
    assert.equal(await cache.getOrBuild('a', build), 'v2');

    stamps.set('a', { mtime: 2, size: 11 });
    assert.equal(await cache.getOrBuild('a', build), 'v3');
  });

  it('does not store non-cacheable results', async () => {
    const cache = makeCache(new Map([['a', { mtime: 1, size: 1 }]]));
    let builds = 0;
    const build = async () => ({ value: null, cacheable: (++builds, false) });

    await cache.getOrBuild('a', build);
    await cache.getOrBuild('a', build);

    assert.equal(builds, 2);
    assert.equal(cache.size, 0);
  });

  it('shares one build between concurrent requests', async () => {
    const cache = makeCache(new Map([['a', { mtime: 1, size: 1 }]]));
    let builds = 0;
    const build = async () => {
      builds++;
      await new Promise(r => setTimeout(r, 10));
      return { value: 'x', cacheable: true };
    };

    const results = await Promise.all([cache.getOrBuild('a', build), cache.getOrBuild('a', build)]);

    assert.deepEqual(results, ['x', 'x']);
    assert.equal(builds, 1);
  });

  it('invalidates cached entries and discards builds in flight', async () => {
    const cache = makeCache(new Map([['a', { mtime: 1, size: 1 }]]));
    let builds = 0;
    const build = async () => ({ value: `v${++builds}`, cacheable: true });

    // 1. Invalidation forces rebuild
    await cache.getOrBuild('a', build);
    cache.invalidate('a');
    assert.equal(await cache.getOrBuild('a', build), 'v2');

    // 2. Invalidation in flight discards pending result
    let release!: () => void;
    const gate = new Promise<void>(r => (release = r));
    const slow = async () => {
      await gate;
      return { value: 'stale', cacheable: true };
    };

    const pending = cache.getOrBuild('a', slow);
    await new Promise(r => setTimeout(r, 0));
    cache.invalidate('a');
    release();
    await pending;

    assert.equal(cache.size, 0);
    assert.equal(await cache.getOrBuild('a', async () => ({ value: 'fresh', cacheable: true })), 'fresh');
  });

  it('builds uncached when the stamp cannot be read and clears the in-flight entry on failure', async () => {
    const cache = makeCache(new Map());
    let builds = 0;

    assert.equal(await cache.getOrBuild('gone', async () => ({ value: `v${++builds}`, cacheable: true })), 'v1');
    await assert.rejects(cache.getOrBuild('gone', async () => { throw new Error('boom'); }), /boom/);
    assert.equal(await cache.getOrBuild('gone', async () => ({ value: 'ok', cacheable: true })), 'ok');
    assert.equal(cache.size, 0);
  });
});

describe('OutlineCache variants', () => {
  it('caches each variant of a file separately and shares the plain entry between callers', async () => {
    const cache = makeCache(new Map([['view.xaml', { mtime: 1, size: 1 }], ['a.cs', { mtime: 1, size: 1 }]]));
    let builds = 0;
    const build = async () => ({ value: `v${++builds}`, cacheable: true });

    assert.equal(await cache.getOrBuild('view.xaml', build, 'rulesA'), 'v1');
    assert.equal(await cache.getOrBuild('view.xaml', build, 'rulesB'), 'v2');
    assert.equal(await cache.getOrBuild('view.xaml', build, 'rulesA'), 'v1');
    assert.equal(await cache.getOrBuild('a.cs', build), 'v3');
    assert.equal(await cache.getOrBuild('a.cs', build), 'v3');
    assert.equal(builds, 3);
  });

  it('drops every variant of a file on invalidate', async () => {
    const cache = makeCache(new Map([['view.xaml', { mtime: 1, size: 1 }]]));
    let builds = 0;
    const build = async () => ({ value: `v${++builds}`, cacheable: true });
    await cache.getOrBuild('view.xaml', build, 'rulesA');
    await cache.getOrBuild('view.xaml', build, 'rulesB');
    await cache.getOrBuild('view.xaml', build);

    cache.invalidate('view.xaml');

    assert.equal(cache.size, 0);
    assert.equal(await cache.getOrBuild('view.xaml', build, 'rulesA'), 'v4');
  });
});

describe('mapWithConcurrency', () => {
  it('preserves order and respects concurrency limit while validating constraints', async () => {
    let active = 0;
    let peak = 0;

    const results = await mapWithConcurrency([1, 2, 3, 4, 5, 6], 2, async (n) => {
      active++;
      peak = Math.max(peak, active);
      await new Promise(r => setTimeout(r, 5));
      active--;
      return n * 2;
    });

    assert.deepEqual(results, [2, 4, 6, 8, 10, 12]);
    assert.equal(peak, 2);

    await assert.rejects(mapWithConcurrency([1], 0, async n => n));
    assert.deepEqual(await mapWithConcurrency([], 4, async n => n), []);
  });
});
