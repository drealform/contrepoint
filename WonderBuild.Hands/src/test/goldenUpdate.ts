/**
 * Writes the "expected" outcome of every golden case from the current core (npm run golden:update). Run it after a
 * deliberate behaviour change or a new case, then review the diff of src/core/golden like code: the golden files are
 * the contract other implementations of the core are held to.
 */
import * as fs from 'fs';
import { locateAndPlan } from '../core/locateAndPlan';
import { inputFor, loadGoldenFiles, outcomeOf } from './goldenCases';

let changed = 0;
for (const { file, cases } of loadGoldenFiles()) {
  for (const c of cases) {
    const outcome = outcomeOf(c, locateAndPlan(inputFor(c)));
    if (JSON.stringify(outcome) !== JSON.stringify(c.expected)) changed++;
    c.expected = outcome;
  }
  // Ranges stay on one line ([1, 0, 1, 21]) so a case reads like the document it describes.
  const json = JSON.stringify(cases, null, 2).replace(/\[\s*(-?\d+(?:,\s*-?\d+)*)\s*\]/g, (_, items: string) => `[${items.split(/,\s*/).join(', ')}]`);
  fs.writeFileSync(file, json + '\n', 'utf8');
}
console.log(`Golden cases updated; ${changed} outcome(s) changed.`);
