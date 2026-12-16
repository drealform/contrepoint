import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { compileGlob, escapeGlob } from '../core/glob';

const glob = (pattern: string) => compileGlob(pattern, false);

describe('VS Code globs matched in code', () => {
  it('matches the scans\' include patterns at any depth, with alternatives', () => {
    const sources = glob('**/*.{cs,ts,tscn}');
    assert.equal(sources.matches('A.cs'), true);
    assert.equal(sources.matches('src/Core/A.cs'), true);
    assert.equal(sources.matches('scenes/Main.tscn'), true);
    assert.equal(sources.matches('src/A.csproj'), false);
    assert.equal(sources.matches('src/A.cs.bak'), false);
    assert.equal(glob('**/*.csproj').matches('src/App/App.csproj'), true);
  });

  it('keeps * and ? within one folder, and ** across any number of them', () => {
    assert.equal(glob('src/*.cs').matches('src/A.cs'), true);
    assert.equal(glob('src/*.cs').matches('src/Core/A.cs'), false);
    assert.equal(glob('src/**/*.cs').matches('src/A.cs'), true);
    assert.equal(glob('src/**/*.cs').matches('src/a/b/A.cs'), true);
    assert.equal(glob('**/?d.ts').matches('x/id.ts'), true);
    assert.equal(glob('**/?d.ts').matches('x/i/d.ts'), false);
  });

  it('drops a folder\'s files when an exclude names the folder, nested alternatives included', () => {
    const exclude = glob('{**/node_modules/**,**/{bin,obj}/**,**/.git}');
    assert.equal(exclude.matchesPathOrFolder('src/App/bin/Debug/App.dll'), true);
    assert.equal(exclude.matchesPathOrFolder('web/node_modules/x/index.js'), true);
    assert.equal(exclude.matchesPathOrFolder('.git/config'), true);
    assert.equal(exclude.matchesPathOrFolder('src/binary/A.cs'), false);
    assert.equal(glob('**/.claude').matchesPathOrFolder('.claude/worktrees/a/src/A.cs'), true);
  });

  it('reads character classes, and treats regex characters as plain text', () => {
    assert.equal(glob('**/[abc].ts').matches('src/b.ts'), true);
    assert.equal(glob('**/[!abc].ts').matches('src/b.ts'), false);
    assert.equal(glob('**/a+b(1).cs').matches('x/a+b(1).cs'), true);
    assert.equal(glob('**/a+b(1).cs').matches('x/aab(1).cs'), false);
  });

  it('reads a bracket that is no class as plain text, and keeps negated classes inside one folder', () => {
    assert.equal(glob('**/[my-id].tsx').matches('app/[my-id].tsx'), true); // y-i is no range: not a class
    assert.equal(glob('**/[post-slug].ts').matches('app/[post-slug].ts'), true);
    assert.equal(glob('a/[!b]c').matches('a//c'), false);
    assert.equal(glob('a/[!b]c').matches('a/xc'), true);
    assert.equal(glob('x[]]y').matches('x]y'), true); // a ']' first belongs to the class
    assert.equal(glob('x[!]]y').matches('x]y'), false);
    assert.equal(glob('x[!]]y').matches('xay'), true);
    assert.equal(glob('a[!-z]b').matches('aqb'), true); // a leading '-' is a character, not a range from '/'
    assert.equal(glob('a[!-z]b').matches('a-b'), false);
    assert.equal(glob('a[!-.]b').matches('axb'), true);
    assert.equal(glob('a[!-.]b').matches('a.b'), false);
  });

  it('escapes a file name so it matches only itself', () => {
    const named = glob(`**/${escapeGlob('[id].tsx')}`);
    assert.equal(named.matches('app/[id].tsx'), true);
    assert.equal(named.matches('app/i.tsx'), false);
    assert.equal(glob(`**/${escapeGlob('a{1,2}*?.cs')}`).matches('src/a{1,2}*?.cs'), true);
    assert.equal(glob(`**/${escapeGlob('a{1,2}*?.cs')}`).matches('src/a1xy.cs'), false);
  });

  it('ignores case when asked, as on Windows and macOS', () => {
    assert.equal(compileGlob('**/*.CS', true).matches('src/a.cs'), true);
    assert.equal(compileGlob('**/*.CS', false).matches('src/a.cs'), false);
  });
});
