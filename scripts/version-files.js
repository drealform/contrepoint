// The app version lives in five files, kept equal: src/Directory.Build.props (the .NET Brains),
// WonderBuild.Hands/package.json and its package-lock.json, and the Godot Brain's project.godot (its export writes the
// version into the exe's file and product version), and the Visual Studio Hands' source.extension.vsixmanifest.
// set-version.js and bump-version.js both go through here.
const fs = require('fs');
const path = require('path');

/** x.y.z with an optional pre-release suffix, e.g. 1.2.0 or 1.2.0-beta.1. */
const VERSION_PATTERN = /^\d+\.\d+\.\d+(?:-[\w.-]+)?$/;

function versionFiles(rootDir) {
  const files = {
    props: path.join(rootDir, 'src', 'Directory.Build.props'),
    pkg: path.join(rootDir, 'WonderBuild.Hands', 'package.json'),
    lock: path.join(rootDir, 'WonderBuild.Hands', 'package-lock.json'),
    godot: path.join(rootDir, 'src', 'WonderBuild.Brain.Godot', 'project.godot'),
    vsix: path.join(rootDir, 'src', 'WonderBuild.Hands.VisualStudio', 'source.extension.vsixmanifest'),
  };
  if (!fs.existsSync(files.props)) throw new Error(`Directory.Build.props not found at: ${files.props}`);
  if (!fs.existsSync(files.pkg)) throw new Error(`package.json not found at: ${files.pkg}`);
  return files;
}

/** The version in Directory.Build.props. */
function readVersion(rootDir) {
  const { props } = versionFiles(rootDir);
  const match = fs.readFileSync(props, 'utf8').match(/<Version>([^<]+)<\/Version>/);
  if (!match || !VERSION_PATTERN.test(match[1].trim())) throw new Error(`No valid <Version> in ${props}`);
  return match[1].trim();
}

/**
 * The next build's version: the patch number plus one, or for a pre-release the release it leads to
 * (1.2.0-beta.1 -> 1.2.0), as `npm version patch` does.
 */
function nextPatch(version) {
  const match = version.match(/^(\d+)\.(\d+)\.(\d+)(-.+)?$/);
  if (!match) throw new Error(`Not a version: ${version}`);
  const [, major, minor, patch, preRelease] = match;
  return preRelease ? `${major}.${minor}.${patch}` : `${major}.${minor}.${Number(patch) + 1}`;
}

/** Writes `version` to all five files. Returns each file's change, for the log. */
function writeVersion(rootDir, version) {
  if (!VERSION_PATTERN.test(version)) throw new Error(`Not a version: ${version}`);
  const files = versionFiles(rootDir);
  const changes = [];

  const props = fs.readFileSync(files.props, 'utf8');
  changes.push({ file: 'src/Directory.Build.props', from: readVersion(rootDir), to: version });
  fs.writeFileSync(files.props, props.replace(/<Version>[^<]+<\/Version>/, `<Version>${version}</Version>`), 'utf8');

  // The top-level "version" is replaced in place, so the file keeps its own formatting.
  const pkg = fs.readFileSync(files.pkg, 'utf8');
  changes.push({ file: 'WonderBuild.Hands/package.json', from: JSON.parse(pkg).version ?? 'unknown', to: version });
  fs.writeFileSync(files.pkg, pkg.replace(/"version":\s*"[^"]+"/, `"version": "${version}"`), 'utf8');

  if (fs.existsSync(files.lock)) {
    try {
      const lock = JSON.parse(fs.readFileSync(files.lock, 'utf8'));
      changes.push({ file: 'WonderBuild.Hands/package-lock.json', from: lock.version ?? 'unknown', to: version });
      lock.version = version;
      if (lock.packages && lock.packages['']) lock.packages[''].version = version;
      fs.writeFileSync(files.lock, JSON.stringify(lock, null, 2) + '\n', 'utf8');
    } catch (err) {
      console.warn(`[WARN] Could not update package-lock.json: ${err.message}`);
    }
  }

  if (fs.existsSync(files.godot)) {
    const project = fs.readFileSync(files.godot, 'utf8');
    const { text, from } = withGodotVersion(project, version);
    changes.push({ file: 'src/WonderBuild.Brain.Godot/project.godot', from, to: version.replace(/-.*$/, '') });
    fs.writeFileSync(files.godot, text, 'utf8');
  }

  // A VSIX version is numbers only, like the Godot exe's: a pre-release suffix is left out.
  if (fs.existsSync(files.vsix)) {
    const manifest = fs.readFileSync(files.vsix, 'utf8');
    const identity = /(<Identity\b[^>]*\bVersion=")([^"]*)(")/;
    const current = manifest.match(identity);
    if (!current) throw new Error('source.extension.vsixmanifest has no <Identity Version="...">.');
    const numeric = version.replace(/-.*$/, '');
    changes.push({ file: 'src/WonderBuild.Hands.VisualStudio/source.extension.vsixmanifest', from: current[2], to: numeric });
    fs.writeFileSync(files.vsix, manifest.replace(identity, `$1${numeric}$3`), 'utf8');
  }

  return changes;
}

/**
 * project.godot with application/config/version set to `version`: replaced where it is, else added after
 * config/name in the [application] section. The export presets leave their file and product version empty, so the
 * exported exe takes this one. A Windows file version is numbers only, so a pre-release suffix is left out
 * (1.2.0-beta.1 -> 1.2.0).
 */
function withGodotVersion(project, version) {
  const eol = project.includes('\r\n') ? '\r\n' : '\n';
  const line = `config/version="${version.replace(/-.*$/, '')}"`;
  const existing = project.match(/^config\/version="([^"]*)"/m);
  if (existing) {
    return { text: project.replace(/^config\/version="[^"]*"/m, line), from: existing[1] };
  }

  const name = project.match(/^\[application\][\s\S]*?^config\/name=[^\r\n]*/m);
  if (!name) throw new Error('project.godot has no [application] config/name to put the version after.');
  const at = name.index + name[0].length;
  return { text: project.slice(0, at) + eol + line + project.slice(at), from: 'none' };
}

module.exports = { VERSION_PATTERN, readVersion, nextPatch, writeVersion };
