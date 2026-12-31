import { createHash, timingSafeEqual } from 'node:crypto';
import type { Job, WebhookEnv } from './env';
import { freshTimestamp, signature, validSignature } from './qq';

const MAX_BODY_BYTES = 65_536;

async function readBody(request: Request): Promise<string | null> {
  if (Number(request.headers.get('Content-Length')) > MAX_BODY_BYTES)
    return null;
  if (!request.body) return '';
  const reader = request.body.getReader();
  const decoder = new TextDecoder();
  let bytes = 0;
  let body = '';
  while (true) {
    const { done, value } = await reader.read();
    if (done) return body + decoder.decode();
    bytes += value.byteLength;
    if (bytes > MAX_BODY_BYTES) {
      await reader.cancel();
      return null;
    }
    body += decoder.decode(value, { stream: true });
  }
}

function clientKey(headers: Headers): string {
  const ip = headers.get('CF-Connecting-IP') || 'unknown';
  if (!ip.includes(':')) return ip;
  // Expand the compressed zero groups before taking the IPv6 /64.
  const [left, right] = ip.split('::');
  const head = left ? left.split(':') : [];
  const tail = right ? right.split(':') : [];
  const groups = [
    ...head,
    ...Array<string>(Math.max(0, 8 - head.length - tail.length)).fill('0'),
    ...tail
  ];
  return (
    groups
      .slice(0, 4)
      .map((group) => Number.parseInt(group, 16).toString(16))
      .join(':') + '::/64'
  );
}

function digest(value: string) {
  return createHash('sha256').update(value).digest();
}

function parseEventTimestamp(value: unknown): number {
  if (typeof value === 'number' && Number.isFinite(value))
    return value < 1e12 ? value * 1000 : value;
  if (typeof value === 'string') {
    if (/^\d+$/.test(value)) {
      const parsed = Number(value);
      if (Number.isFinite(parsed))
        return parsed < 1e12 ? parsed * 1000 : parsed;
    }
    const parsed = Date.parse(value);
    if (Number.isFinite(parsed)) return parsed;
  }
  return NaN;
}

export default {
  async fetch(request: Request, env: WebhookEnv): Promise<Response> {
    if (new URL(request.url).pathname !== '/webhook')
      return new Response('Not found', { status: 404 });
    if (request.method !== 'POST')
      return new Response('Method not allowed', { status: 405 });
    if (!env.QQ_BOT_APP_ID || !env.QQ_BOT_APP_SECRET)
      return new Response('Missing bot credentials', { status: 500 });
    const key = clientKey(request.headers);
    if (!(await env.WEBHOOK_RATE_LIMITER.limit({ key })).success)
      return new Response('Too Many Requests', { status: 429 });
    const body = await readBody(request);
    if (body === null)
      return new Response('Payload Too Large', { status: 413 });
    let payload: { op?: number; t?: string; d?: Record<string, unknown> };
    try {
      payload = JSON.parse(body);
    } catch {
      return new Response('Invalid JSON', { status: 400 });
    }
    if (
      payload === null ||
      typeof payload !== 'object' ||
      Array.isArray(payload)
    )
      return new Response('Invalid payload', { status: 400 });
    const d = payload.d;
    if (payload.op === 13) {
      if (!(await env.WEBHOOK_CHALLENGE_RATE_LIMITER.limit({ key })).success)
        return new Response('Too Many Requests', { status: 429 });
      if (
        !timingSafeEqual(
          digest(request.headers.get('X-Bot-Appid') ?? ''),
          digest(env.QQ_BOT_APP_ID)
        )
      )
        return new Response('Unauthorized', { status: 401 });
      // QQ uses the callback key here too. Never sign a JSON object as a token.
      if (
        !freshTimestamp(d?.event_ts, Date.now()) ||
        typeof d.plain_token !== 'string' ||
        !/^[A-Za-z0-9_-]{1,128}$/.test(d.plain_token)
      )
        return new Response('Invalid challenge', { status: 400 });
      return Response.json({
        plain_token: d.plain_token,
        signature: signature(env.QQ_BOT_APP_SECRET, d.event_ts + d.plain_token)
      });
    }
    if (!validSignature(env.QQ_BOT_APP_SECRET, request.headers, body))
      return new Response('Unauthorized', { status: 401 });
    // Event type only: the message text and member ids stay out of logs.
    console.log(JSON.stringify({ op: payload.op, t: payload.t }));
    if (payload.op === 0 && payload.t === 'GROUP_AT_MESSAGE_CREATE' && d) {
      const author = d.author as Record<string, unknown> | undefined;
      if (
        typeof d.id !== 'string' ||
        typeof d.group_openid !== 'string' ||
        typeof author?.member_openid !== 'string' ||
        typeof d.timestamp !== 'string'
      ) {
        console.log(
          JSON.stringify({
            dropped: 'fields',
            keys: Object.keys(d),
            author: author ? Object.keys(author) : null
          })
        );
        return new Response('Invalid event', { status: 400 });
      }
      const timestamp = Date.parse(d.timestamp);
      if (!Number.isFinite(timestamp))
        return new Response('Invalid timestamp', { status: 400 });
      if (
        Date.now() - timestamp < 280_000 &&
        timestamp <= Date.now() + 30_000
      ) {
        const job: Job = {
          kind: 'at_message',
          messageId: d.id,
          groupId: d.group_openid,
          memberId: author.member_openid,
          content: typeof d.content === 'string' ? d.content : '',
          timestamp
        };
        // A successful ACK means the Queue accepted the job, not just waitUntil.
        await env.JOBS.send(job);
      } else console.log(JSON.stringify({ dropped: 'stale', at: d.timestamp }));
    } else if (
      payload.op === 0 &&
      (payload.t === 'GROUP_ADD_ROBOT' || payload.t === 'GROUP_DEL_ROBOT')
    ) {
      if (typeof d?.group_openid !== 'string' || !d.group_openid) {
        console.log(
          JSON.stringify({ dropped: 'fields', keys: Object.keys(d ?? {}) })
        );
        return new Response('Invalid event', { status: 400 });
      }
      const timestamp = parseEventTimestamp(d.timestamp);
      if (!Number.isFinite(timestamp))
        return new Response('Invalid timestamp', { status: 400 });
      const now = Date.now();
      if (timestamp < now - 300_000 || timestamp > now + 30_000) {
        console.log(JSON.stringify({ dropped: 'stale', at: d.timestamp }));
        return Response.json({ op: 12 });
      }
      const job: Job = {
        kind: payload.t === 'GROUP_ADD_ROBOT' ? 'group_add' : 'group_del',
        groupId: d.group_openid,
        timestamp
      };
      await env.JOBS.send(job);
    }
    return Response.json({ op: 12 });
  }
};
