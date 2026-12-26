// Run once per change set. Derive the next version from HEAD so retries are safe.
const { execFileSync } = require('node:child_process');
const { readFileSync, writeFileSync } = require('node:fs');
const { resolve } = require('node:path');

const root = resolve(__dirname, '..');
const gradle = 'android/app/build.gradle.kts';
const head = execFileSync('git', ['show', 'HEAD:' + gradle], { cwd: root, encoding: 'utf8' });
const namePattern = /(?<=versionName = ")\d+\.\d+\.\d+(?=")/;
const codePattern = /(?<=versionCode = )\d+\b/;
const [, major, minor, patch] = head.match(/versionName = "(\d+)\.(\d+)\.(\d+)"/);
const versions = {
  '--patch': `${major}.${minor}.${Number(patch) + 1}`,
  '--minor': `${major}.${Number(minor) + 1}.0`,
  '--major': `${Number(major) + 1}.0.0`,
};
const bump = process.argv[2] || '--patch';
if (!Object.hasOwn(versions, bump)) throw new Error('Expected --patch, --minor or --major');
const version = versions[bump];
const code = String(Number(head.match(codePattern)[0]) + 1);

// Check every target before changing any files. Keep unrelated edits and line endings.
const edits = [];
function sync(file, replacements) {
  const path = resolve(root, file);
  const original = readFileSync(path, 'utf8');
  let text = original;
  for (const [pattern, value] of replacements) {
    const match = text.match(pattern);
    if (!match) throw new Error(`Missing version field in ${file}: ${pattern}`);
    if (file === gradle && match[0] !== head.match(pattern)[0] && match[0] !== value) {
      throw new Error(`Unexpected local version ${match[0]} in ${file}`);
    }
    text = text.replace(pattern, value);
  }
  if (text !== original) edits.push([path, text]);
}

sync(gradle, [[namePattern, version], [codePattern, code]]);
sync('README.md', [
  [/(?<=^# WinkVPN )\d+\.\d+\.\d+/, version],
  [/(?<=dist\/WinkVPN-v)\d+\.\d+\.\d+(?=\.exe)/, version],
]);
sync('windows/Directory.Build.props', [
  [/(?<=<Version>)\d+\.\d+\.\d+(?=<\/Version>)/, version],
]);
sync('windows/src/WinkVPN.Windows/app.manifest', [
  [/(?<=assemblyIdentity version=")\d+\.\d+\.\d+(?=\.0")/, version],
]);
for (const [path, text] of edits) writeFileSync(path, text);
console.log(`WinkVPN v${version}, Android versionCode ${code} (${edits.length} files updated)`);
