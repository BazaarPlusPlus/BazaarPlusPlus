import { createPrivateKey, createPublicKey, sign, verify } from 'node:crypto';
import { Buffer } from 'node:buffer';
import type { AtMessageJob } from './env';

// QQ's published Ed25519 seed derivation and validation vectors:
// https://bot.q.qq.com/wiki/develop/api-v2/dev-prepare/interface-framework/sign.html
function privateKey(secret: string) {
  if (!secret) throw new Error('Missing QQ bot secret');
  let seed = Buffer.from(secret);
  while (seed.length < 32) seed = Buffer.concat([seed, seed]);
  return createPrivateKey({
    key: Buffer.concat([
      Buffer.from('302e020100300506032b657004220420', 'hex'),
      seed.subarray(0, 32)
    ]),
    format: 'der',
    type: 'pkcs8'
  });
}
export function signature(secret: string, value: string): string {
  return sign(null, Buffer.from(value), privateKey(secret)).toString('hex');
}
export function freshTimestamp(value: unknown, nowMs: number): value is string {
  return (
    typeof value === 'string' &&
    /^\d{10}$/.test(value) &&
    Math.abs(Number(value) * 1000 - nowMs) <= 300_000
  );
}
export function validSignature(
  secret: string,
  headers: Headers,
  body: string,
  nowMs = Date.now()
): boolean {
  const sig = headers.get('X-Signature-Ed25519') ?? '';
  const timestamp = headers.get('X-Signature-Timestamp');
  return (
    freshTimestamp(timestamp, nowMs) &&
    /^[0-9a-f]{128}$/i.test(sig) &&
    verify(
      null,
      Buffer.from(timestamp + body),
      createPublicKey(privateKey(secret)),
      Buffer.from(sig, 'hex')
    )
  );
}
export class QQError extends Error {
  constructor(
    readonly code: number,
    readonly status: number
  ) {
    super(`QQ request failed (${status}, ${code})`);
  }
}
const tokens = new Map<string, { value: string; expires: number }>();
export function clearTokenCache() {
  tokens.clear();
}
const MAX_QQ_RESPONSE_BYTES = 65_536;
async function readBody(response: Response): Promise<Record<string, unknown>> {
  if (!response.body) throw new QQError(0, response.status);
  if (Number(response.headers.get('Content-Length')) > MAX_QQ_RESPONSE_BYTES) {
    await response.body.cancel().catch(() => {});
    throw new QQError(0, response.status);
  }
  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let bytes = 0;
  let text = '';
  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      bytes += value.byteLength;
      if (bytes > MAX_QQ_RESPONSE_BYTES) {
        await reader.cancel().catch(() => {});
        throw new QQError(0, response.status);
      }
      text += decoder.decode(value, { stream: true });
    }
  } finally {
    reader.releaseLock();
  }
  try {
    return JSON.parse(text + decoder.decode()) ?? {};
  } catch {
    throw new QQError(0, response.status);
  }
}

export class QQClient {
  constructor(
    private readonly credentials: {
      QQ_BOT_APP_ID: string;
      QQ_BOT_APP_SECRET: string;
    },
    private readonly signal: AbortSignal
  ) {}
  private async post(
    path: string,
    body: object,
    retry = true
  ): Promise<Record<string, unknown>> {
    const appId = this.credentials.QQ_BOT_APP_ID;
    let token = tokens.get(appId);
    if (!token || !(Date.now() < token.expires)) {
      const response = await fetch(
        'https://bots.qq.com/app/getAppAccessToken',
        {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          signal: this.signal,
          body: JSON.stringify({
            appId: this.credentials.QQ_BOT_APP_ID,
            clientSecret: this.credentials.QQ_BOT_APP_SECRET
          })
        }
      );
      const data = await readBody(response);
      if (
        !response.ok ||
        typeof data.access_token !== 'string' ||
        !data.access_token
      )
        throw new QQError(0, response.status);
      const ttl = Number(data.expires_in);
      const seconds = Number.isFinite(ttl) && ttl > 0 ? ttl : 7200;
      token = {
        value: data.access_token,
        expires: Date.now() + (seconds - 120) * 1000
      };
      tokens.set(appId, token);
    }
    const response = await fetch(`https://api.sgroup.qq.com${path}`, {
      method: 'POST',
      headers: {
        Authorization: `QQBot ${token.value}`,
        'Content-Type': 'application/json'
      },
      body: JSON.stringify(body),
      signal: this.signal
    });
    const data: Record<string, unknown> =
      response.status === 401 ? {} : await readBody(response);
    const code = Number(data.code ?? 0);
    if (
      response.status === 401 ||
      [11200, 11241, 11242, 11243, 11244].includes(code) ||
      /token.*(invalid|expired|过期|无效|失效)|(invalid|expired).*token/i.test(
        typeof data.message === 'string' ? data.message : ''
      )
    ) {
      if (response.status === 401) await response.body?.cancel();
      if (tokens.get(appId)?.value === token.value) tokens.delete(appId);
      if (retry) return this.post(path, body, false);
      throw new QQError(code, response.status);
    }
    if (!response.ok || code) throw new QQError(code, response.status);
    return data;
  }
  async text(job: AtMessageJob, content: string): Promise<void> {
    await this.post(`/v2/groups/${encodeURIComponent(job.groupId)}/messages`, {
      msg_type: 0,
      content,
      msg_id: job.messageId,
      msg_seq: 1
    });
  }
  async image(job: AtMessageJob, image: Uint8Array): Promise<void> {
    if (image.length > 5 * 1024 * 1024)
      throw new Error('Report image exceeds QQ upload limit');
    const file = await this.post(
      `/v2/groups/${encodeURIComponent(job.groupId)}/files`,
      {
        file_type: 1,
        srv_send_msg: false,
        file_data: Buffer.from(image).toString('base64')
      }
    );
    if (typeof file.file_info !== 'string')
      throw new Error('QQ upload returned no image');
    await this.post(`/v2/groups/${encodeURIComponent(job.groupId)}/messages`, {
      msg_type: 7,
      media: { file_info: file.file_info },
      msg_id: job.messageId,
      msg_seq: 1
    });
  }
}
