const fs = require('fs');
const path = require('path');
const { VERSION_PATTERN, writeVersion } = require('./version-files');

// Parse arguments: accept version and optional root directory
let targetVersion = null;
let rootDir = path.resolve(__dirname, '..');

for (let i = 2; i < process.argv.length; i++) {
  const arg = process.argv[i];
  if (VERSION_PATTERN.test(arg) && !targetVersion) {
    targetVersion = arg;
  } else if (fs.existsSync(arg) && fs.statSync(arg).isDirectory()) {
    rootDir = path.resolve(arg);
  }
}

if (!targetVersion) {
  console.error('[ERROR] Missing or invalid target version argument.');
  console.error('Usage: node scripts/set-version.js <version> [rootDir]');
  console.error('Examples: node scripts/set-version.js 0.3.0');
  console.error('          node scripts/set-version.js 1.2.5-beta.1');
  process.exit(1);
}

try {
  console.log(`Setting version to "${targetVersion}" across repository (root: ${rootDir})...`);
  for (const change of writeVersion(rootDir, targetVersion)) {
    console.log(` - ${change.file}: ${change.from} -> ${change.to}`);
  }
  console.log(`[SUCCESS] Version successfully synchronized to ${targetVersion}.`);
} catch (err) {
  console.error(`[ERROR] ${err.message}`);
  process.exit(1);
}
