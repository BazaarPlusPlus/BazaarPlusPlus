import { validIdentifier } from '../bundle/manifest';
import { apiError } from '../errors';

const SHA256_HEX = /^[0-9a-f]{64}$/;
const INSTALLATION_ID_MIN = 16;
const INSTALLATION_ID_MAX = 64;
export const REVOKE_SECRET_MIN = 32;
export const REVOKE_SECRET_MAX = 128;

export function readInstallationId(body: Record<string, unknown>): string {
  const value = body.installation_id;
  if (typeof value !== 'string') {
    throw apiError('invalid_body', 'installation_id must be a string', {
      details: { field: 'installation_id' }
    });
  }
  const trimmed = value.trim();
  if (
    trimmed.length < INSTALLATION_ID_MIN ||
    trimmed.length > INSTALLATION_ID_MAX ||
    !validIdentifier(trimmed)
  ) {
    throw apiError('invalid_body', 'installation_id is invalid', {
      details: { field: 'installation_id' }
    });
  }
  return trimmed;
}

export function readRevokeHash(body: Record<string, unknown>): string {
  const value = body.revoke_hash;
  if (typeof value !== 'string' || !SHA256_HEX.test(value)) {
    throw apiError('invalid_body', 'revoke_hash is invalid', {
      details: { field: 'revoke_hash' }
    });
  }
  return value;
}

export function readOptionalReplace(body: Record<string, unknown>): boolean {
  if (body.replace === undefined) return false;
  if (typeof body.replace !== 'boolean') {
    throw apiError('invalid_body', 'replace must be a boolean', {
      details: { field: 'replace' }
    });
  }
  return body.replace;
}
