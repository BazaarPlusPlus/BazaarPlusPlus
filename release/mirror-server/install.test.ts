import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { afterEach, beforeEach, expect, it } from 'vite-plus/test';

const test = it.skipIf(process.platform === 'win32');
const mirror = '/srv/bpp-mirror/bazaarplusplus';
const oldCommand = `rrsync -wo -no-del -no-overwrite ${mirror}`;
const keys = `# keep this comment
restrict,command="${oldCommand}" ssh-ed25519 fixture-key mirror
ssh-ed25519 other-key admin
`;
let root: string;
let authorized: string;
let config: string;

beforeEach(() => {
  root = fs.mkdtempSync(path.join(os.tmpdir(), 'mirror-install-'));
  authorized = path.join(root, '.ssh', 'authorized_keys');
  config = path.join(root, 'bpp-mirror.conf');
  fs.mkdirSync(path.dirname(authorized));
  fs.writeFileSync(authorized, keys);
  fs.writeFileSync(config, 'previous config');
  // Keep privileged paths and operations inside the fixture.
  const installer = fs
    .readFileSync(path.join(import.meta.dirname, 'install.sh'), 'utf8')
    .replace('[[ $EUID == 0 ]]', 'true')
    .replace('/etc/ssh/sshd_config.d/', './')
    .replace('/root/bpp-mirror.', './bpp-mirror.');
  fs.writeFileSync(path.join(root, 'install.sh'), installer);
  fs.copyFileSync(
    path.join(import.meta.dirname, 'bpp-mirror-pull.sh'),
    path.join(root, 'bpp-mirror-pull.sh')
  );
  const mock = (name: string, body: string) =>
    fs.writeFileSync(path.join(root, name), '#!/bin/bash\nset -eu\n' + body, {
      mode: 0o755
    });
  mock('getent', 'echo "bpp-mirror:x:1:1::${PWD}:/bin/bash"');
  mock(
    'runuser',
    `
[[ $1 == -u && $2 == bpp-mirror && $3 == -- ]]
shift 3
[[ $* == "test -w ${mirror}" ]] && exit 0
exec 3<&-
exec "$@"`
  );
  for (const tool of ['install', 'ssh-keygen', 'curl', 'sha256sum'])
    mock(tool, 'exit 0');
  mock('sshd', 'if [[ $1 == -T ]]; then echo "$EFFECTIVE"; fi');
  mock('systemctl', 'echo "$*" >> services');
  if (process.platform === 'darwin')
    mock('mv', '[[ $1 == -T ]]; shift; exec /bin/mv "$@"');
});
afterEach(() => fs.rmSync(root, { recursive: true, force: true }));

function install(effective: string, searchPath = `${root}:/usr/bin:/bin`) {
  const result = spawnSync('/bin/bash', ['install.sh'], {
    cwd: root,
    encoding: 'utf8',
    env: { PATH: searchPath, EFFECTIVE: effective }
  });
  if (result.error) throw result.error;
  return result;
}

const settings = 'ClientAliveInterval 15\nClientAliveCountMax 3';
test.each([settings.toLowerCase(), settings])(
  'installs with fd 3 closed and effective settings %s',
  (effective) => {
    const result = install(effective);
    expect(result.status, result.stderr).toBe(0);
    expect(fs.readFileSync(authorized, 'utf8')).toBe(
      keys.replace(
        `restrict,command="${oldCommand}"`,
        `command="/usr/local/bin/bpp-mirror-pull ${mirror}",restrict`
      )
    );
    expect(fs.statSync(authorized).mode & 0o777).toBe(0o600);
    expect(fs.readdirSync(path.dirname(authorized))).toEqual([
      'authorized_keys'
    ]);
    expect(fs.readFileSync(path.join(root, 'services'), 'utf8')).toContain(
      'reload ssh'
    );
  }
);

test('restores the config and leaves keys untouched for incorrect settings', () => {
  const result = install(settings.replace('15', '150'));
  expect(result.status).toBe(1);
  expect(result.stderr).toContain('check sshd Include and Match order');
  expect(fs.readFileSync(config, 'utf8')).toBe('previous config');
  expect(fs.readFileSync(authorized, 'utf8')).toBe(keys);
});

test('names a missing prerequisite on stderr', () => {
  const result = install(settings, path.join(root, 'empty'));
  expect(result.status).toBe(1);
  expect(result.stderr).toContain('missing prerequisite: curl');
});
