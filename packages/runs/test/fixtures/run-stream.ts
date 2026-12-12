import { readFileSync } from 'node:fs';

export const FIXTURE_RUN_ID = '00000000-0000-4000-8000-000000000001';
export const FIXTURE_ACCOUNT_ID = '00000000-0000-4000-8000-000000000002';

/** The sanitized real Run shared by the projection tests, browser preview and demos. */
export function streamRunPayload(): Buffer {
  return Buffer.from(
    readFileSync(new URL('./run-stream.payload.b64', import.meta.url), 'utf8'),
    'base64'
  );
}
