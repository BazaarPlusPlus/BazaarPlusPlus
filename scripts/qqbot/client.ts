import fs from 'node:fs';
import crypto from 'node:crypto';

const API = 'https://api.sgroup.qq.com';
const MD5_10M_BYTES = 10002432;
// Binary (file_data) uploads are limited to 5 MB; larger files use chunks.
export const MAX_IMAGE_BYTES = 5 * 1024 * 1024;

export interface Group {
  name: string;
  openid: string;
}

export interface GroupsConfig {
  test: Group;
  release: Group[];
  heroReport: string[];
}

export function loadGroups(): GroupsConfig {
  return JSON.parse(
    fs.readFileSync(new URL('./groups.json', import.meta.url), 'utf8')
  ) as GroupsConfig;
}

export function groupsNamed(config: GroupsConfig, names: string[]): Group[] {
  const known = [config.test, ...config.release];
  return names.map((name) => {
    const group = known.find((g) => g.name === name);
    if (!group) throw new Error(`no group named ${name} in groups.json`);
    return group;
  });
}

function parseBody(text: string): Record<string, unknown> | undefined {
  try {
    return JSON.parse(text || '{}') as Record<string, unknown>;
  } catch {
    return undefined;
  }
}

export class QQError extends Error {
  readonly status: number;
  readonly code: number | undefined;
  constructor(where: string, status: number, body: string) {
    super(`${where} ${status} ${body}`);
    this.status = status;
    const code = parseBody(body)?.code;
    this.code = typeof code === 'number' ? code : undefined;
  }
}

export interface QQClientOptions {
  fetchImpl?: typeof fetch;
  sleepImpl?: (ms: number) => Promise<void>;
  now?: () => number;
  maxAttempts?: number;
  baseDelayMs?: number;
}

function authRejected(status: number, data?: Record<string, unknown>) {
  return (
    status === 401 ||
    [11200, 11241, 11242, 11243, 11244].includes(Number(data?.code)) ||
    (typeof data?.message === 'string' &&
      /token.*(invalid|expired|过期|无效|失效)|(invalid|expired).*token/i.test(
        data.message
      ))
  );
}

interface AccessTokenResponse {
  access_token?: string;
  expires_in?: number | string;
}

interface UploadPrepareResponse {
  block_size: number | string;
  upload_id: string;
  parts: { index: number; presigned_url: string }[];
  upload_config?: { retry_timeout?: number; retry_delay?: number };
}

/** The group files response; file_info goes into a msg_type 7 message. */
export interface GroupInfo {
  group_openid?: string;
  name?: string;
  member_count?: number;
  max_member_count?: number;
}

export interface GroupFileResponse {
  file_info: string;
}

const hash = (alg: string, buf: Buffer) =>
  crypto.createHash(alg).update(buf).digest('hex');
const sleep = (ms: number) => new Promise<void>((r) => setTimeout(r, ms));

export function createClient(
  env: NodeJS.ProcessEnv = process.env,
  {
    fetchImpl = fetch,
    sleepImpl = sleep,
    now = Date.now,
    maxAttempts = 3,
    baseDelayMs = 1000
  }: QQClientOptions = {}
) {
  const appId = env.QQ_BOT_APP_ID;
  const appSecret = env.QQ_BOT_APP_SECRET ?? '';
  if (!appId || !appSecret)
    throw new Error(
      'QQ_BOT_APP_ID and QQ_BOT_APP_SECRET are not set; run through `bun scripts/workspace.ts run qqbot --` (config.toml [qqbot])'
    );

  // Refresh the two-hour token during long sends.
  let token = { value: '', expires: 0 };
  async function backoff(attempt: number, res?: Response) {
    const header = res?.status === 429 ? res.headers.get('Retry-After') : null;
    const seconds = header?.trim() ? Number(header) : NaN;
    await sleepImpl(
      Number.isFinite(seconds) && seconds >= 0
        ? Math.min(seconds * 1000, 30_000)
        : baseDelayMs * 2 ** (attempt - 1)
    );
  }

  async function getAppAccessToken() {
    for (let attempt = 1; ; attempt++) {
      let res: Response;
      let data: AccessTokenResponse | undefined;
      try {
        res = await fetchImpl('https://bots.qq.com/app/getAppAccessToken', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ appId, clientSecret: appSecret })
        });
        data = parseBody(await res.text());
      } catch {
        if (attempt >= maxAttempts)
          throw new QQError('getAppAccessToken', 0, 'network failure');
        await backoff(attempt);
        continue;
      }
      if (
        res.ok &&
        typeof data?.access_token === 'string' &&
        data.access_token
      ) {
        const ttl = Number(data.expires_in);
        const seconds = Number.isFinite(ttl) && ttl > 0 ? ttl : 7200;
        return {
          value: data.access_token,
          expires: now() + Math.max(0, seconds - 120) * 1000
        };
      }
      if (attempt >= maxAttempts || (res.status !== 429 && res.status < 500))
        throw new QQError(
          'getAppAccessToken',
          res.status,
          'token request failed'
        );
      await backoff(attempt, res);
    }
  }

  async function authHeaders() {
    if (!token.value || now() >= token.expires)
      token = await getAppAccessToken();
    return {
      Authorization: `QQBot ${token.value}`,
      'Content-Type': 'application/json'
    };
  }

  async function request<T>(
    method: 'GET' | 'POST',
    route: string,
    body: object | undefined,
    { idempotent }: { idempotent: boolean }
  ): Promise<T> {
    const payload = JSON.stringify(body);
    for (let attempt = 1; ; attempt++) {
      const headers = await authHeaders();
      let res: Response;
      let text: string;
      try {
        res = await fetchImpl(API + route, { method, headers, body: payload });
        text = await res.text();
      } catch {
        if (!idempotent || attempt >= maxAttempts)
          throw new QQError(route, 0, 'network failure');
        await backoff(attempt);
        continue;
      }
      const data = parseBody(text);
      const rejected = authRejected(res.status, data);
      if (
        res.ok &&
        data &&
        !rejected &&
        !(typeof data.code === 'number' && data.code !== 0)
      )
        return data as T;

      // Only explicit auth and rate-limit rejections are safe to replay for messages.
      const error = new QQError(
        route,
        res.status,
        text
          .replaceAll(token.value, '[redacted]')
          .replaceAll(appSecret, '[redacted]')
      );
      if (rejected) token = { value: '', expires: 0 };
      if (
        attempt >= maxAttempts ||
        (!rejected && res.status !== 429 && (!idempotent || res.status < 500))
      )
        throw error;
      await backoff(attempt, res);
    }
  }

  const upload = <T>(route: string, body: object): Promise<T> =>
    request<T>('POST', route, body, { idempotent: true });
  const send = (group: string, body: object) =>
    request('POST', `/v2/groups/${group}/messages`, body, {
      idempotent: false
    });

  // Chunked file upload. URL upload does not work: QQ cannot fetch from the
  // R2 CDN (40093007).
  async function uploadFile(
    group: string,
    buf: Buffer,
    name: string
  ): Promise<GroupFileResponse> {
    const prep = await upload<UploadPrepareResponse>(
      `/v2/groups/${group}/upload_prepare`,
      {
        file_type: 4,
        file_size: String(buf.length),
        file_name: name,
        md5: hash('md5', buf),
        sha1: hash('sha1', buf),
        md5_10m: hash('md5', buf.subarray(0, MD5_10M_BYTES))
      }
    );
    const blockSize = Number(prep.block_size);
    const retryMs = (prep.upload_config?.retry_timeout ?? 300) * 1000;
    const delayMs = (prep.upload_config?.retry_delay ?? 1) * 1000;
    // Part indexes start at 1, not 0; the offset counts from the lowest index.
    const base = Math.min(...prep.parts.map((p) => p.index));
    for (const part of prep.parts) {
      const offset = (part.index - base) * blockSize;
      const chunk = buf.subarray(
        offset,
        Math.min(buf.length, offset + blockSize)
      );
      for (let attempt = 1; ; attempt++) {
        const put = await fetchImpl(part.presigned_url, {
          method: 'PUT',
          body: chunk
        }).catch((e: Error) => ({ ok: false, status: e.message }));
        if (put.ok) break;
        if (attempt >= maxAttempts)
          throw new Error(
            `${name}: PUT part ${part.index} failed: ${put.status}`
          );
        await sleepImpl(delayMs);
      }
      const deadline = now() + retryMs;
      for (;;) {
        try {
          await upload(`/v2/groups/${group}/upload_part_finish`, {
            upload_id: prep.upload_id,
            part_index: part.index,
            block_size: String(chunk.length),
            md5: hash('md5', chunk)
          });
          break;
        } catch (e) {
          const code = (e as QQError).code;
          if (![850012, 40093001].includes(code ?? NaN) || now() > deadline)
            throw e;
          await sleepImpl(delayMs);
        }
      }
    }
    return upload<GroupFileResponse>(`/v2/groups/${group}/files`, {
      file_type: 4,
      srv_send_msg: false,
      file_name: name,
      upload_id: prep.upload_id
    });
  }

  async function uploadImage(
    group: string,
    buf: Buffer,
    name: string
  ): Promise<GroupFileResponse> {
    if (buf.length > MAX_IMAGE_BYTES)
      throw new Error(`${name} is ${buf.length} bytes, over the 5 MB limit`);
    return upload<GroupFileResponse>(`/v2/groups/${group}/files`, {
      file_type: 1,
      srv_send_msg: false,
      file_name: name,
      file_data: buf.toString('base64')
    });
  }

  return {
    sendMarkdown: (group: string, content: string) =>
      send(group, {
        msg_type: 2,
        markdown: { content }
      }),
    sendMedia: (group: string, fileInfo: string) =>
      send(group, {
        msg_type: 7,
        media: { file_info: fileInfo }
      }),
    getGroupInfo: (group: string) =>
      request<GroupInfo>(
        'GET',
        `/v2/groups/${encodeURIComponent(group)}/info`,
        undefined,
        { idempotent: true }
      ),
    uploadFile,
    uploadImage
  };
}

export function remedy(
  code: number | undefined,
  group?: string
): string | null {
  if (code === 40034105)
    return `${group ?? 'The group'}: the group owner must re-add the bot from mobile QQ and enable 「设置主动推送消息能力」 under 「设置权限」.`;
  if (code === 40093002)
    return 'The daily QQ file upload quota is used up; resume tomorrow.';
  return null;
}
