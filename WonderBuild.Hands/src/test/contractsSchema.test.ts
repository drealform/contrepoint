import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as path from 'path';

/**
 * types.generated.ts and contracts.schema.json come from the same C# contracts (WonderBuild.Contracts); hosts in
 * TypeScript use the first, hosts in other languages the second. They must describe the same contracts.
 */
const IPC_DIR = path.resolve(__dirname, '../../src/ipc');

interface TsContract {
  kind: 'interface' | 'type';
  fields: Map<string, boolean>; // field -> optional
  members: string[];
}

function readTypeScriptContracts(): Map<string, TsContract> {
  const source = fs.readFileSync(path.join(IPC_DIR, 'types.generated.ts'), 'utf8').replace(/\r\n/g, '\n');
  const contracts = new Map<string, TsContract>();
  for (const m of source.matchAll(/export type (\w+) = ([^;]+);/g)) {
    contracts.set(m[1], { kind: 'type', fields: new Map(), members: [...m[2].matchAll(/'(\w+)'/g)].map((x) => x[1]) });
  }
  for (const m of source.matchAll(/export interface (\w+) \{\n([\s\S]*?)\n\}/g)) {
    const fields = new Map<string, boolean>();
    for (const f of m[2].matchAll(/^\s+(\w+)(\?)?:/gm)) fields.set(f[1], f[2] === '?');
    contracts.set(m[1], { kind: 'interface', fields, members: [] });
  }
  return contracts;
}

describe('contracts.schema.json', () => {
  const schema = JSON.parse(fs.readFileSync(path.join(IPC_DIR, 'contracts.schema.json'), 'utf8'));
  const ts = readTypeScriptContracts();

  it('defines exactly the contracts the TypeScript types define', () => {
    assert.deepEqual(Object.keys(schema.$defs).sort(), [...ts.keys()].sort());
  });

  it('gives every contract the same fields, required exactly where TypeScript has them non-optional', () => {
    for (const [name, contract] of ts) {
      const def = schema.$defs[name];
      if (contract.kind === 'type') {
        assert.deepEqual(def.enum, contract.members, name);
        continue;
      }
      assert.deepEqual(Object.keys(def.properties).sort(), [...contract.fields.keys()].sort(), name);
      const required = [...contract.fields].filter(([, optional]) => !optional).map(([field]) => field).sort();
      assert.deepEqual([...def.required].sort(), required, name);
    }
  });

  it('resolves every reference and starts without a byte-order mark', () => {
    const raw = fs.readFileSync(path.join(IPC_DIR, 'contracts.schema.json'));
    assert.notEqual(raw[0], 0xef);
    const refs = [...JSON.stringify(schema).matchAll(/"#\/\$defs\/(\w+)"/g)].map((m) => m[1]);
    assert.deepEqual(refs.filter((r) => !(r in schema.$defs)), []);
  });
});
