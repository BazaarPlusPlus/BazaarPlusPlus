import { z } from 'zod';

const integrityFinding = z
  .strictObject({
    code: z.enum([
      'extra_loader_plugin',
      'extra_plugin_file',
      'foreign_harmony_owner',
      'manifest_missing',
      'manifest_invalid',
      'manifest_version_mismatch',
      'manifest_file_hash_mismatch',
      'manifest_signature_invalid',
      'launch_record_untrusted',
      'dev_build_detected',
      'probe_error'
    ]),
    detail: z
      .string()
      .regex(/^[A-Za-z0-9._-]{1,64}$/)
      .nullish()
  })
  .transform(({ code, detail }) =>
    detail == null ? { code } : { code, detail }
  );

export const environmentIntegritySchema = z.strictObject({
  schema_version: z.literal(1),
  verdict: z.enum(['clean', 'dirty', 'unverified_build', 'dev_build']),
  stage: z.enum(['startup', 'action']),
  has_minisign_verification: z.boolean(),
  findings: z.array(integrityFinding).max(16)
});

export type ValidatedEnvironmentIntegrityFinding = z.infer<
  typeof integrityFinding
>;
export type ValidatedEnvironmentIntegrity = z.infer<
  typeof environmentIntegritySchema
>;

export const BUNDLE_ID = /^[0-7][0-9A-HJKMNP-TV-Z]{25}$/;
export const IDENTIFIER = /^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$/;

export interface ValidatedRunProjection {
  hero: string | null;
  ended_at_ms: number | null;
  victories: number | null;
  losses: number | null;
  prestige: number | null;
  final_player_rank: string | null;
  final_player_rating: number | null;
  final_player_rating_delta: number | null;
  final_player_peak_rating: number | null;
}

export interface ValidatedBattleProjection {
  battle_id: string;
  recorded_at_ms: number;
  day: number;
  hour: number;
  encounter_id: string | null;
  combat_kind: string;
  result: string;
  winner_combatant_id: string;
  loser_combatant_id: string;
  is_final_battle: boolean;
  player: CombatantProjection;
  opponent: CombatantProjection;
}

export interface CombatantProjection {
  account_id: string;
  display_name: string;
  hero_id: string | null;
  hero_name: string | null;
  rank: string | null;
  rating: number | null;
  level: number | null;
  prestige: number | null;
  victories: number | null;
}

export interface ValidatedBundleDescriptor {
  bundleId: string;
  runId: string;
  uploaderAccountId: string;
  createdAtMs: number;
  environmentIntegrity: ValidatedEnvironmentIntegrity | null;
  bundlerVersion: string | null;
  manifestBytes: number;
  objectBytes: number;
  objectKey: string;
  run: { offset: number; length: number; sha256: string };
  screenshot: null | {
    offset: number;
    length: number;
    sha256: string;
  };
  runProjection: ValidatedRunProjection | null;
  battles: ValidatedBattleProjection[];
}

export function validObjectKey(key: string): boolean {
  return /^bundles\/\d{4}-\d{2}-\d{2}\/[0-7][0-9A-HJKMNP-TV-Z]{25}\.bundle$/.test(
    key
  );
}

export function validBundleId(value: string): boolean {
  return BUNDLE_ID.test(value);
}

export const ZERO_UUID = '00000000-0000-0000-0000-000000000000';

export function isZeroUuid(id: string): boolean {
  return id.toLowerCase() === ZERO_UUID;
}

export function validIdentifier(value: string): boolean {
  return IDENTIFIER.test(value);
}
