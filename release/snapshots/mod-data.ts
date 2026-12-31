import fs from 'node:fs';
import crypto from 'node:crypto';
import {
  RELEASE_BUCKET,
  putReplaceable,
  r2StoreFromEnvironment
} from '../storage/r2-store.ts';
import type { ObjectStore } from '../storage/r2-store.ts';
import { purgeCdnUrls } from '../storage/cf-purge.ts';
import type { PurgeCallback } from '../storage/cf-purge.ts';

export type ModDataName = 'supporters' | 'voice-lines' | 'zh-names';

export interface ModDataEntry {
  key: string;
  minBytes: number;
}

export interface UploadModDataOptions {
  store?: Pick<ObjectStore, 'get' | 'put'>;
  purge?: PurgeCallback;
  log?: (line: string) => void;
}

// Minimum sizes must match the mod's RemoteEmbeddedData.targets so builds can embed these files.
export const MOD_DATA_PREFIX = 'mod-data';
export const MOD_DATA: Readonly<Record<ModDataName, ModDataEntry>> =
  Object.freeze({
    supporters: { key: 'supporters/supporter-list.json', minBytes: 2 },
    'voice-lines': { key: 'voice-lines/voice-lines.json', minBytes: 102400 },
    'zh-names': { key: 'zh-names/zh-names.json', minBytes: 10240 }
  });

function isRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

function requireString(value: unknown, label: string): string {
  if (typeof value !== 'string' || value.trim() === '')
    throw new Error(`${label} must be a non-empty string`);
  return value.trim();
}

function roundToEven(value: number): number {
  const floor = Math.floor(value);
  const difference = value - floor;
  if (difference > 0.5) return floor + 1;
  if (difference < 0.5) return floor;
  return floor % 2 === 0 ? floor : floor + 1;
}

function validateSupporters(value: unknown): void {
  if (!Array.isArray(value) || value.length === 0)
    throw new Error('supporters must be a non-empty array');
  for (const [index, item] of value.entries()) {
    if (!isRecord(item))
      throw new Error(`supporters[${index}] must be an object`);
    requireString(item.name, `supporters[${index}].name`);
    if (
      typeof item.tier !== 'number' ||
      !Number.isInteger(item.tier) ||
      item.tier <= 0
    )
      throw new Error(`supporters[${index}].tier must be a positive integer`);
  }
}

function voiceLineHash(lines: readonly Record<string, unknown>[]): string {
  const canonical = lines
    .map((line) => {
      const stem = requireString(line.stem, 'voice line stem');
      const english = typeof line.english === 'string' ? line.english : '';
      const chinese = typeof line.chinese === 'string' ? line.chinese : '';
      const duration = Math.max(
        0,
        Math.fround(
          typeof line.durationSeconds === 'number' ? line.durationSeconds : 0
        )
      );
      const centis = roundToEven(duration * 100);
      return `${stem}\x1f${english}\x1f${chinese}\x1f${centis}`;
    })
    .join('\x1e');
  return `sha256:${crypto.createHash('sha256').update(canonical, 'utf8').digest('hex')}`;
}

function validateVoiceLines(value: unknown): void {
  if (!isRecord(value)) throw new Error('voice-lines must be an object');
  if (value.schemaVersion !== 1)
    throw new Error('voice-lines schemaVersion must be 1');
  if (
    typeof value.contentHash !== 'string' ||
    !/^sha256:[0-9a-f]{64}$/i.test(value.contentHash)
  )
    throw new Error('voice-lines contentHash is invalid');
  if (!Array.isArray(value.lines) || value.lines.length === 0)
    throw new Error('voice-lines.lines must be a non-empty array');
  if (
    typeof value.count !== 'number' ||
    !Number.isInteger(value.count) ||
    value.count !== value.lines.length
  )
    throw new Error('voice-lines count does not match lines');

  const lines: Record<string, unknown>[] = [];
  const stems = new Set<string>();
  for (const [index, item] of value.lines.entries()) {
    if (!isRecord(item))
      throw new Error(`voice-lines.lines[${index}] must be an object`);
    const stem = requireString(item.stem, `voice-lines.lines[${index}].stem`);
    if (
      item.english !== undefined &&
      item.english !== null &&
      typeof item.english !== 'string'
    )
      throw new Error(`voice-lines.lines[${index}].english is invalid`);
    if (
      item.chinese !== undefined &&
      item.chinese !== null &&
      typeof item.chinese !== 'string'
    )
      throw new Error(`voice-lines.lines[${index}].chinese is invalid`);
    const english = typeof item.english === 'string' ? item.english : '';
    const chinese = typeof item.chinese === 'string' ? item.chinese : '';
    if (!english.trim() && !chinese.trim())
      throw new Error(`voice-lines.lines[${index}] has no text`);
    if (
      typeof item.durationSeconds !== 'number' ||
      !Number.isFinite(item.durationSeconds) ||
      item.durationSeconds < 0
    )
      throw new Error(`voice-lines.lines[${index}].durationSeconds is invalid`);
    const key = stem.toLocaleLowerCase('en-US');
    if (stems.has(key))
      throw new Error(`voice-lines has duplicate stem ${stem}`);
    stems.add(key);
    lines.push(item);
  }
  if (
    voiceLineHash(lines).toLowerCase() !==
    String(value.contentHash).toLowerCase()
  )
    throw new Error('voice-lines contentHash does not match lines');
}

function validateNameMap(value: unknown, label: string): void {
  if (!isRecord(value)) throw new Error(`${label} must be an object`);
  for (const [key, item] of Object.entries(value)) {
    if (!key.trim()) throw new Error(`${label} contains an empty key`);
    requireString(item, `${label}.${key}`);
  }
}

function validateZhNames(value: unknown): void {
  if (!isRecord(value)) throw new Error('zh-names must be an object');
  validateNameMap(value.heroes, 'zh-names.heroes');
  validateNameMap(value.names, 'zh-names.names');
  validateNameMap(value.cards, 'zh-names.cards');
  if (Object.keys(value.heroes as object).length === 0)
    throw new Error('zh-names.heroes must not be empty');
}

function validateModData(name: ModDataName, value: unknown): void {
  if (name === 'supporters') validateSupporters(value);
  else if (name === 'voice-lines') validateVoiceLines(value);
  else validateZhNames(value);
}

export function modDataObject(name: string, bytes: Buffer): string {
  const entries: Readonly<Partial<Record<string, ModDataEntry>>> = MOD_DATA;
  const entry = entries[name];
  if (!entry)
    throw new Error(
      `mod data must be one of ${Object.keys(MOD_DATA).join(', ')}`
    );
  if (bytes.length < entry.minBytes)
    throw new Error(`${name} is smaller than ${entry.minBytes} bytes`);
  let value: unknown;
  try {
    value = JSON.parse(bytes.toString('utf8')) as unknown;
  } catch {
    throw new Error(`${name} is not valid JSON`);
  }
  validateModData(name as ModDataName, value);
  return entry.key;
}

export async function uploadModData(
  name: string,
  file: string,
  { store, purge, log }: UploadModDataOptions = {}
): Promise<string> {
  const storeProvided = store !== undefined;
  const bytes = fs.readFileSync(file);
  const key = modDataObject(name, bytes);
  store ??= r2StoreFromEnvironment(process.env, {
    bucket: RELEASE_BUCKET,
    prefix: MOD_DATA_PREFIX
  });
  await putReplaceable(store, key, bytes, 'application/json');
  if (purge || !storeProvided)
    await purgeCdnUrls(
      [`https://cdn.bazaarplusplus.com/${MOD_DATA_PREFIX}/${key}`],
      { purge, log }
    );
  return `https://cdn.bazaarplusplus.com/${MOD_DATA_PREFIX}/${key}`;
}

if (import.meta.main) {
  const [name, file] = process.argv.slice(2);
  try {
    if (!name || !file)
      throw new Error(
        'usage: bun release/snapshots/mod-data.ts <supporters|voice-lines|zh-names> <file>'
      );
    process.stdout.write(`${await uploadModData(name, file)}\n`);
  } catch (error) {
    process.stderr.write(`${error instanceof Error ? error.message : error}\n`);
    process.exitCode = 2;
  }
}
