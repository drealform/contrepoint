// Builds dist/wb-locator.exe (wb-locator on Linux/macOS): a Node single executable application holding the bundled
// helper, so editors can run it without Node installed (https://nodejs.org/api/single-executable-applications.html).
//
// 1. node --experimental-sea-config writes the blob (Node only, nothing downloaded);
// 2. a copy of this Node binary receives the blob through postject, which is NOT a dependency of this repository:
//    install it once with `npm install --no-save postject` in WonderBuild.Locator (downloads it from npm), then rerun.
// The executable is about the size of node.exe (~80-90 MB) and runs only on this platform and architecture.
'use strict';
const { execFileSync } = require('child_process');
const fs = require('fs');
const path = require('path');

const root = path.resolve(__dirname, '..');
const dist = path.join(root, 'dist');
const bundle = path.join(dist, 'wb-locator.js');
const blob = path.join(dist, 'wb-locator.blob');
const configFile = path.join(dist, 'sea-config.json');
const exe = path.join(dist, process.platform === 'win32' ? 'wb-locator.exe' : 'wb-locator');
const fuse = 'NODE_SEA_FUSE_fce680ab2cc467b6e072b8b5df1996b2';

if (!fs.existsSync(bundle)) throw new Error('dist/wb-locator.js is missing: run npm run build first.');

fs.writeFileSync(configFile, JSON.stringify({ main: bundle, output: blob, disableExperimentalSEAWarning: true }, null, 2));
execFileSync(process.execPath, ['--experimental-sea-config', configFile], { stdio: 'inherit' });
console.log(`Blob: ${path.relative(root, blob)}`);

let postjectCli;
try {
  postjectCli = require.resolve('postject/dist/cli.js', { paths: [root] });
} catch {
  console.error('postject is not installed, so the blob cannot be put into an executable yet.');
  console.error('Install it in WonderBuild.Locator with: npm install --no-save postject   (downloads it from npm)');
  console.error('then run: npm run sea');
  process.exit(2);
}

fs.copyFileSync(process.execPath, exe);
const args = [postjectCli, exe, 'NODE_SEA_BLOB', blob, '--sentinel-fuse', fuse];
if (process.platform === 'darwin') args.push('--macho-segment-name', 'NODE_SEA');
execFileSync(process.execPath, args, { stdio: 'inherit' });

// Smoke check: the executable answers locator/info.
const answer = execFileSync(exe, [], { input: '{"jsonrpc":"2.0","id":"1","method":"locator/info"}\n' }).toString().trim();
console.log(`Built ${path.relative(root, exe)} (${(fs.statSync(exe).size / 1024 / 1024).toFixed(1)} MB): ${answer}`);
