import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { afterEach, beforeEach, expect, it } from 'vite-plus/test';

const test = it.skipIf(process.platform === 'win32');
const script = path.join(import.meta.dirname, 'bpp-mirror-pull.sh');
const version = '6.6.1';
const build = 'abcdef123456';
const file = 'BazaarPlusPlus_6.6.1_android-aarch64.apk';
const url = `https://cdn.bazaarplusplus.com/installer/candidates/${version}/${build}/android-aarch64/app/${file}`;
const digest = crypto.createHash('sha256').update('bytes').digest('hex');
const command = [version, build, file, url, '5', digest].join(' ');
let root: string;
let dir: string;
let dest: string;

beforeEach(() => {
  root = fs.mkdtempSync(path.join(os.tmpdir(), 'mirror-server-'));
  dir = path.join(root, version, build);
  dest = path.join(dir, file);
  const mock = (name: string, body: string) =>
    fs.writeFileSync(path.join(root, name), '#!/bin/bash\nset -eu\n' + body, {
      mode: 0o755
    });
  // Linux runs GNU coreutils directly. Adapt the local macOS tools for this fixture.
  if (process.platform === 'darwin') {
    mock('stat', 'exec /usr/bin/stat -f%z "$3"');
    mock('sha256sum', 'exec shasum -a 256 "$@"');
  }
  mock(
    'curl',
    `
while [[ $1 != --output ]]; do shift; done
[[ $3 == "$SOURCE" ]]
if [[ $MODE == TERM || $MODE == INT ]]; then
  # Model a download that finishes opening its output after the stop request.
  trap '' TERM
  kill -"$MODE" "$PPID"
  sleep 0.1
fi
printf bytes > "$2"
case "$MODE" in
  fail) exit 22 ;;
  cancel) kill -TERM "$PPID"; exec sleep 2 ;;
  race) printf bytes > "$DEST" ;;
  conflict) printf other > "$DEST" ;;
esac`
  );
});
afterEach(() => fs.rmSync(root, { recursive: true, force: true }));

function pull(input = command, mode = '', source = url) {
  const result = spawnSync('bash', [script, root], {
    encoding: 'utf8',
    env: {
      ...process.env,
      PATH: `${root}:${process.env.PATH}`,
      SSH_ORIGINAL_COMMAND: input,
      SOURCE: source,
      DEST: dest,
      MODE: mode
    }
  });
  if (result.error) throw result.error;
  return result;
}

test.each([
  'android-aarch64/app',
  'windows-x86_64/installer',
  'darwin-aarch64/installer'
])(
  'pulls from %s and validates existing files without downloading again',
  (folder) => {
    const source = url.replace('android-aarch64/app', folder);
    const input = command.replace(url, source);
    const result = pull(input, '', source);
    expect(result.status, result.stderr).toBe(0);
    const stat = fs.statSync(dest);
    expect(stat.mode & 0o777).toBe(0o644);
    expect(fs.readFileSync(dest, 'utf8')).toBe('bytes');
    expect(pull(input, 'fail', source).status).toBe(0);
    expect(fs.statSync(dest).ino).toBe(stat.ino);
    fs.writeFileSync(dest, 'other');
    const conflict = pull(input, '', source);
    expect(conflict.status).toBe(1);
    expect(conflict.stderr).toContain('SHA-256 mismatch');
    expect(fs.readFileSync(dest, 'utf8')).toBe('other');
    expect(fs.readdirSync(dir)).toEqual([file]);
  }
);

test.each(['race', 'conflict'])(
  'checks the file published during a pull (%s)',
  (mode) => {
    const result = pull(command, mode);
    expect(result.status).toBe(mode === 'race' ? 0 : 1);
    expect(fs.readFileSync(dest, 'utf8')).toBe(
      mode === 'race' ? 'bytes' : 'other'
    );
    expect(fs.readdirSync(dir)).toEqual([file]);
  }
);

test.each([
  [command.replace(digest, '0'.repeat(64)), '', 'SHA-256 mismatch'],
  [command.replace(' 5 ', ' 6 '), '', 'size mismatch'],
  [command, 'fail', ''],
  [command, 'cancel', '']
])('cleans failed pull %s %s', (input, mode, message) => {
  const result = pull(input, mode);
  expect(result.status).not.toBe(0);
  expect(result.stderr).toContain(message);
  expect(fs.readdirSync(dir)).toEqual([]);
});

test.each(['TERM', 'INT'])(
  'cleans up when %s arrives before curl opens the output',
  (signal) => {
    const result = pull(command, signal);
    expect(result.status, result.stderr).toBe(1);
    expect(fs.readdirSync(dir)).toEqual([]);
  }
);

test('rejects noncanonical commands before creating a directory', () => {
  for (const input of [
    '',
    command + ' extra',
    command + '\nwhoami',
    command.replace(' ', '  '),
    command.replaceAll(version, '06.6.1'),
    command.replaceAll(version, '../../etc'),
    command.replaceAll(build, 'ABCDEF123456'),
    command.replaceAll(build, 'abcd'),
    command.replace(' 5 ', ' 0 '),
    command.replace(' 5 ', ' -1 '),
    command.replace(digest, digest.toUpperCase()),
    command.slice(0, -1),
    ...['../file', 'foo..apk', 'a/b', 'a;id', '$(id)', 'a%2fb', '-option'].map(
      (name) => command.replaceAll(file, name)
    ),
    ...[
      url.replace('cdn.', 'evil.'),
      url.replace('https:', 'http:'),
      url.replace(build, 'a'.repeat(12)),
      url.replace(version, '6.6.2'),
      url.replace('/app/', '/app/../'),
      url + '?query',
      url + '.bak',
      url + ';id'
    ].map((source) => command.replace(url, source))
  ]) {
    const result = pull(input);
    expect(result.status, input).toBe(1);
    expect(result.stderr, input).toContain('mirror:');
  }
  expect(fs.existsSync(path.join(root, version))).toBe(false);
});

test('refuses directory and file symlinks', () => {
  fs.mkdirSync(path.join(root, version));
  fs.symlinkSync(root, dir);
  expect(pull().status).toBe(1);
  fs.unlinkSync(dir);
  fs.mkdirSync(dir);
  const other = path.join(root, 'other');
  fs.writeFileSync(other, 'bytes');
  fs.symlinkSync(other, dest);
  expect(pull().status).toBe(1);
  expect(fs.lstatSync(dest).isSymbolicLink()).toBe(true);
});
