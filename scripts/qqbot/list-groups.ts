#!/usr/bin/env node
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import { createClient, loadGroups, type GroupInfo } from './client.ts';

interface GroupRow {
  group_openid: string;
  active: number;
  first_seen_at_ms: number;
  last_seen_at_ms: number;
}

interface WranglerD1Result {
  results?: GroupRow[];
  success?: boolean;
}

const repoRoot = path.resolve(import.meta.dirname, '..', '..');
const botDir = path.join(repoRoot, 'bazaarplusplus-bot');

const query = spawnSync(
  'bun',
  [
    'run',
    'wrangler',
    'd1',
    'execute',
    'bazaarplusplus-bot-db',
    '--remote',
    '--json',
    '-c',
    'wrangler.consumer.toml',
    '--command',
    'SELECT group_openid, active, first_seen_at_ms, last_seen_at_ms FROM groups ORDER BY active DESC, last_seen_at_ms DESC'
  ],
  { cwd: botDir, encoding: 'utf8' }
);

if (query.status !== 0) {
  process.stderr.write(query.stderr || query.stdout || 'wrangler d1 failed\n');
  process.exit(query.status ?? 1);
}

const parsed = JSON.parse(query.stdout) as WranglerD1Result[];
const rows = parsed[0]?.results ?? [];
const config = loadGroups();
const known = new Map<string, string>([
  [config.test.openid, `${config.test.name} (test)`],
  ...config.release.map((g): [string, string] => [g.openid, g.name])
]);

const qq =
  process.env.QQ_BOT_APP_ID && process.env.QQ_BOT_APP_SECRET
    ? createClient()
    : null;

if (!rows.length) {
  console.log(
    'No groups recorded in bazaarplusplus-bot-db yet. Add the bot or @mention it in a group first.'
  );
  process.exit(0);
}

const discoveredNew: { name: string; openid: string }[] = [];
for (const row of rows) {
  const knownLabel = known.get(row.group_openid);
  let info: GroupInfo | null = null;
  if (qq) {
    info = await qq.getGroupInfo(row.group_openid).catch(() => null);
  }
  const status = row.active ? 'active' : 'removed';
  const tag = knownLabel ? `known: ${knownLabel}` : 'NEW';
  const liveName = info?.name ?? '(unknown name)';
  const members =
    typeof info?.member_count === 'number'
      ? ` (${info.member_count} members)`
      : '';
  const lastSeen = new Date(row.last_seen_at_ms).toISOString();
  console.log(
    `[${tag}] ${row.group_openid} | ${status} | ${liveName}${members} | last=${lastSeen}`
  );
  if (!knownLabel && row.active) {
    discoveredNew.push({
      name: info?.name ?? 'TODO_GROUP_NAME',
      openid: row.group_openid
    });
  }
}

if (discoveredNew.length) {
  console.log('\nSuggested entries for scripts/qqbot/groups.json:');
  console.log(JSON.stringify(discoveredNew, null, 2));
}
