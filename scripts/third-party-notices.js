// Writes THIRD-PARTY-NOTICES.md: every NuGet package whose files ship in a Brain build, plus the components that are
// not NuGet packages (Godot, the .NET runtime, whisper.cpp, the Whisper model), with licence, copyright and the full
// licence texts. Run after a restore of the two Brains and the terminal:  node scripts/third-party-notices.js
// INVARIANT: the package list comes from the restore output (project.assets.json), never typed by hand, so a new
// dependency cannot ship without a notice.
const fs = require('fs');
const path = require('path');
const os = require('os');

const repo = path.resolve(__dirname, '..');
const assetsFiles = [
  'src/WonderBuild.Brain.Wpf/obj/project.assets.json',
  'src/WonderBuild.Brain.Godot/.godot/mono/temp/obj/project.assets.json',
  'src/WonderBuild.Brain.Terminal/obj/project.assets.json',
];
const packagesRoot = process.env.NUGET_PACKAGES || path.join(os.homedir(), '.nuget', 'packages');
const licenceTexts = path.join(__dirname, 'licenses');
const output = path.join(repo, 'THIRD-PARTY-NOTICES.md');

/** Components that ship but are not NuGet packages. */
const extraComponents = [
  {
    name: 'Godot Engine', version: '4.8', licence: 'MIT', url: 'https://godotengine.org',
    copyright: 'Copyright (c) 2014-present Godot Engine contributors. Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.',
    note: 'Godot Brain only. Godot bundles third-party components under their own licences, listed in its COPYRIGHT.txt (https://github.com/godotengine/godot/blob/master/COPYRIGHT.txt).',
  },
  {
    name: '.NET runtime', version: '10.0', licence: 'MIT', url: 'https://github.com/dotnet/runtime',
    copyright: 'Copyright (c) .NET Foundation and Contributors.',
    note: 'In the builds that include .NET (WPF standalone, Godot). Its own third-party notices: https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT',
  },
  {
    name: 'whisper.cpp', version: 'as in Whisper.net.Runtime', licence: 'MIT', url: 'https://github.com/ggml-org/whisper.cpp',
    copyright: 'Copyright (c) 2023-2024 The ggml authors.',
    note: 'The native speech-recognition library inside Whisper.net.Runtime.',
  },
  {
    name: 'Whisper base model (OpenAI)', version: 'base, ggml format', licence: 'MIT', url: 'https://github.com/openai/whisper',
    copyright: 'Copyright (c) 2022 OpenAI.',
    note: 'Not shipped: downloaded on first use of dictation.',
  },
  {
    name: 'Phonon', version: '0.10.2', licence: 'Apache-2.0', url: 'https://github.com/gradium-ai/xn-ptts',
    copyright: 'Gradium. The model builds on Pocket TTS and the Mimi codec by Kyutai.',
    note: 'The ptts program, the 31M English model and its voices. Not shipped: downloaded only when the user installs the Phonon narrator.',
  },
];

function readJson(file) {
  return JSON.parse(fs.readFileSync(file, 'utf8'));
}

/** Packages whose files reach the build through MSBuild targets rather than runtime assets (native libraries). */
const shippedThroughBuildTargets = [/^Whisper\.net\.Runtime(\..+)?$/];

/** Packages for the Godot editor only; an export does not contain them. */
const editorOnly = [/^GodotSharpEditor$/];

/** Packages that put a runtime or native file into the build (placeholders like _._ do not count). */
function shippedPackages(assetsFile) {
  const assets = readJson(path.join(repo, assetsFile));
  const shipped = new Set();
  for (const targetName of Object.keys(assets.targets)) {
    for (const [idAndVersion, entry] of Object.entries(assets.targets[targetName])) {
      if (entry.type !== 'package') continue;
      const id = idAndVersion.split('/')[0];
      if (editorOnly.some(re => re.test(id))) continue;
      const files = [...Object.keys(entry.runtime || {}), ...Object.keys(entry.runtimeTargets || {}), ...Object.keys(entry.native || {})];
      if (files.some(f => !f.endsWith('/_._')) || shippedThroughBuildTargets.some(re => re.test(id))) shipped.add(idAndVersion);
    }
  }
  return shipped;
}

/** Copyleft licences that would bind the whole product; reported loudly so they are never shipped by accident. */
const copyleft = /GNU (AFFERO |LESSER )?GENERAL PUBLIC LICENSE|^(A|L)?GPL-/i;

function tag(xml, name) {
  const match = xml.match(new RegExp(`<${name}(?:\\s[^>]*)?>([\\s\\S]*?)</${name}>`));
  return match ? match[1].trim().replace(/\s+/g, ' ') : '';
}

function packageInfo(idAndVersion) {
  const [id, version] = idAndVersion.split('/');
  const folder = path.join(packagesRoot, id.toLowerCase(), version.toLowerCase());
  const nuspec = fs.readFileSync(path.join(folder, `${id.toLowerCase()}.nuspec`), 'utf8');
  const licenceElement = nuspec.match(/<license\s+type="(\w+)"[^>]*>([^<]+)<\/license>/);
  let licence = '';
  let licenceFileText = null;
  if (licenceElement && licenceElement[1] === 'expression') {
    licence = licenceElement[2].trim();
  } else if (licenceElement) {
    licenceFileText = fs.readFileSync(path.join(folder, licenceElement[2].trim()), 'utf8');
    licence = copyleft.test(licenceFileText) ? `${licenceFileText.match(copyleft)[0]} (its LICENSE file, below)` : 'its LICENSE file (below)';
  } else if (tag(nuspec, 'licenseUrl')) {
    licence = tag(nuspec, 'licenseUrl');
  }
  const repository = nuspec.match(/<repository[^>]*url="([^"]+)"/);
  return {
    name: id, version, licence: licence || 'not stated in the package', licenceFileText,
    url: tag(nuspec, 'projectUrl') || (repository && repository[1]) || `https://www.nuget.org/packages/${id}/${version}`,
    copyright: tag(nuspec, 'copyright') || `Authors: ${tag(nuspec, 'authors')}`,
  };
}

const ids = new Set();
for (const file of assetsFiles) {
  if (!fs.existsSync(path.join(repo, file))) throw new Error(`${file} is missing: restore the Brains first.`);
  for (const id of shippedPackages(file)) ids.add(id);
}
const packages = [...ids].sort((a, b) => a.localeCompare(b, 'en', { sensitivity: 'base' })).map(packageInfo);
const all = [...packages, ...extraComponents];

const known = new Set(fs.readdirSync(licenceTexts).map(f => path.basename(f, '.txt')));
const used = [...new Set(all.map(c => c.licence).filter(l => known.has(l)))].sort();
const missing = all.filter(c => !known.has(c.licence) && !c.licenceFileText);
const copyleftComponents = all.filter(c => copyleft.test(c.licence) || (c.licenceFileText && copyleft.test(c.licenceFileText)));
if (missing.length) {
  throw new Error(`No licence text for: ${missing.map(c => `${c.name} (${c.licence})`).join(', ')}. ` +
    `Add scripts/licenses/<SPDX id>.txt, or check the package's licence by hand.`);
}

const lines = [
  '# Third-party notices',
  '',
  'Contrepoint includes the components below. Each is used under its own licence, whose full text follows the table.',
  'This file is generated by `scripts/third-party-notices.js` from the restore output; do not edit it by hand.',
  '',
  '| Component | Version | Licence | Copyright | Notes |',
  '|---|---|---|---|---|',
  ...all.map(c => `| [${c.name}](${c.url}) | ${c.version} | ${c.licence} | ${c.copyright.replace(/\|/g, '\\|')} | ${c.note || ''} |`),
  '',
];
for (const licence of used) {
  lines.push(`## ${licence}`, '', '```text', fs.readFileSync(path.join(licenceTexts, `${licence}.txt`), 'utf8').trim(), '```', '');
}
for (const component of all.filter(c => c.licenceFileText)) {
  lines.push(`## ${component.name} ${component.version}: LICENSE`, '', '```text', component.licenceFileText.trim(), '```', '');
}
fs.writeFileSync(output, lines.join('\n'));
console.log(`Wrote ${path.relative(repo, output)}: ${packages.length} packages, ${extraComponents.length} other components, licences ${used.join(', ')}.`);
if (copyleftComponents.length) {
  console.error(`COPYLEFT: ${copyleftComponents.map(c => `${c.name} ${c.version}`).join(', ')}. ` +
    'A copyleft licence binds the product it ships in; resolve it before a release.');
  process.exitCode = 2;
}
