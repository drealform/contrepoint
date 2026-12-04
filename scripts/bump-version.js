const path = require('path');
const { readVersion, nextPatch, writeVersion } = require('./version-files');

const rootDir = process.argv[2] ? path.resolve(process.argv[2]) : path.resolve(__dirname, '..');

try {
  const oldVersion = readVersion(rootDir);
  const newVersion = nextPatch(oldVersion);
  writeVersion(rootDir, newVersion);
  console.log(`[VERSION] Successfully bumped version: ${oldVersion} -> ${newVersion}`);
} catch (err) {
  console.error(`[ERROR] ${err.message}`);
  process.exit(1);
}
