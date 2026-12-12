import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { expect, test, type TestContext } from 'vite-plus/test';

const script = path.join(import.meta.dirname, 'analyzer-state.sh');

// Exercise the CLI's ordered include/exclude filters on one file per stage.
const harness = `
sleep() { :; }
selected() {
  local include=yes
  while (( $# )); do
    case "$1" in
      --include|--exclude)
        if [[ $file == $2 ]]; then
          if [[ $1 == --include ]]; then include=yes; else include=no; fi
        fi
        shift ;;
    esac
    shift
  done
  [[ $include == yes ]]
}
aws() {
  if [[ $3 == s3://* ]]; then
    cp -R "$PWD/remote/." "$4/"
    return
  fi
  shift 4
  local action=upload file
  if [[ " $* " == *" --delete "* ]]; then action=mirror; fi
  for file in facts/hourly/source_hour=2026-12-10T12/{battle_cards.parquet,_commit.json} facts/sealed/source_day=2026-12-10.json; do
    selected "$@" || continue
    echo "$action $(basename "$file")"
    if [[ -n $FAIL_FILE && $file == *"$FAIL_FILE" ]]; then
      if [[ $FAIL_ONCE != yes || ! -e retried ]]; then
        touch retried
        return 1
      fi
    fi
  done
  return 0
}
source "$0"
`;

function fixture(t: TestContext) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'analyzer-state-'));
  t.onTestFinished(() => fs.rmSync(dir, { recursive: true, force: true }));
  function run(mode: string, failFile = '', once = false) {
    const result = spawnSync('bash', ['-c', harness, script, mode], {
      cwd: dir,
      encoding: 'utf8',
      env: {
        PATH: process.env.PATH,
        BPP_DATA_ROOT: path.join(dir, 'data'),
        BPP_ANALYZER_STATE_BUCKET: 'bucket',
        BPP_ANALYZER_STATE_PREFIX: 'state',
        CLOUDFLARE_ACCOUNT_ID: 'test',
        AWS_ACCESS_KEY_ID: 'test',
        AWS_SECRET_ACCESS_KEY: 'test',
        FAIL_FILE: failFile,
        FAIL_ONCE: once ? 'yes' : 'no'
      }
    });
    return { status: result.status, calls: result.stdout.trim().split('\n') };
  }
  return { dir, run };
}

const parquet = 'upload battle_cards.parquet';
const commit = 'upload _commit.json';

test('a timeout retries data before committing, then prunes in reverse order', (t) => {
  const { run } = fixture(t);
  expect(run('push', 'battle_cards.parquet', true)).toEqual({
    status: 0,
    calls: [
      parquet,
      parquet,
      commit,
      'mirror source_day=2026-12-10.json',
      'mirror _commit.json',
      'mirror battle_cards.parquet'
    ]
  });
});

test('failed runs also order uploads and never delete', (t) => {
  const { run } = fixture(t);
  expect(run('push-new')).toEqual({
    status: 0,
    calls: [parquet, commit, 'upload source_day=2026-12-10.json']
  });
  expect(run('push-new', '_commit.json')).toEqual({
    status: 1,
    calls: [parquet, commit, commit, commit]
  });
});

test('exhausted data retries leave no new commit or seal', (t) => {
  const { run } = fixture(t);
  expect(run('push', 'battle_cards.parquet')).toEqual({
    status: 1,
    calls: [parquet, parquet, parquet]
  });
});

test('pull discards only hours without a commit so intake can rebuild them', (t) => {
  const { dir, run } = fixture(t);
  const partial = 'facts/hourly/source_hour=2026-12-10T12';
  const committed = 'facts/hourly/source_hour=2026-12-10T13';
  for (const hour of [partial, committed]) {
    fs.mkdirSync(path.join(dir, 'remote', hour), { recursive: true });
    fs.writeFileSync(path.join(dir, 'remote', hour, 'runs.parquet'), '');
  }
  fs.writeFileSync(path.join(dir, 'remote', committed, '_commit.json'), '{}');
  expect(run('pull').status).toBe(0);
  expect(fs.existsSync(path.join(dir, 'data', partial))).toBe(false);
  expect(fs.readdirSync(path.join(dir, 'data', committed)).sort()).toEqual([
    '_commit.json',
    'runs.parquet'
  ]);
});
