import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { findSymbolAtPath, normalizeSymbolPath, symbolPathSegments } from '../core/symbolPath';
import { SymbolKind } from '../core/symbols';

interface Sym { name: string; kind: number; line: number; children?: Sym[] }
const sym = (name: string, kind: number, line: number, ...children: Sym[]): Sym => ({ name, kind, line, children });

const tree: Sym[] = [
  sym('WonderBuild.Core', SymbolKind.Namespace, 0,
    sym('Repository<T>', SymbolKind.Class, 1,
      sym('Find(System.String id)', SymbolKind.Method, 2),
      sym('Find(int id)', SymbolKind.Method, 3)),
    sym('Runner', SymbolKind.Class, 6,
      sym('Find()', SymbolKind.Method, 7)))
];

describe('symbol paths', () => {
  it('drops generic arguments and never splits on dots inside parameters', () => {
    assert.equal(normalizeSymbolPath('Repository<T>.Find(System.String id)'), 'Repository.Find');
    assert.equal(normalizeSymbolPath('Map<string, List<int>>.Get'), 'Map.Get');
    assert.deepEqual(symbolPathSegments('Ns.Repo<Ns.Item>.Run(System.Int32)'), ['Ns', 'Repo', 'Run']);
  });

  it('finds a member of a generic type, written with or without its type parameters', () => {
    assert.equal(findSymbolAtPath(tree, 'Repository<T>.Find(System.String)')?.line, 2);
    assert.equal(findSymbolAtPath(tree, 'Repository.Find')?.line, 2);
  });

  it('matches a dotted namespace name against as many path segments', () => {
    assert.equal(findSymbolAtPath(tree, 'WonderBuild.Core.Runner.Find')?.line, 7);
    assert.equal(findSymbolAtPath(tree, 'WonderBuild.Core.Repository')?.line, 1);
  });

  it('stays case-sensitive and gives up on an ambiguous bare name', () => {
    assert.equal(findSymbolAtPath(tree, 'runner.Find'), undefined);
    assert.equal(findSymbolAtPath(tree, 'Gone.Find'), undefined);
  });
});
