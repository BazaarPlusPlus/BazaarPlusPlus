/** The Website account API: `handleWebApiRequest` in bazaarplusplus-server owns it. */

import {
  REVIEW_BADGES,
  REVIEW_TITLES,
  type ReviewBadgeId,
  type ReviewTitleId
} from '../runs/review-ids';

export type AccountRecord = {
  run_id: string;
  hero: string | null;
  victories: number | null;
  losses: number | null;
  prestige: number | null;
  final_player_rank: string | null;
  final_player_rating: number | null;
  final_player_rating_delta: number | null;
  final_player_peak_rating: number | null;
  ended_at_ms: number;
};

export type Me = {
  email: string;
  game: {
    user_name: string | null;
    linked_at_ms: number;
    can_upgrade_sdk?: boolean;
  } | null;
};

export type BindCode = { code: string; expires_at_ms: number };

export class AccountHttpError extends Error {
  readonly status: number;
  /** `error.code` of the server's error envelope, when it sent one. */
  readonly code: string | null;

  constructor(status: number, code: string | null) {
    super(code ?? String(status));
    this.status = status;
    this.code = code;
  }
}

/** The session is gone: the page hands over to sign-in. */
export function isSignedOut(error: unknown): boolean {
  return (
    error instanceof AccountHttpError &&
    error.status === 401 &&
    (error.code === null || error.code === 'unauthorized')
  );
}

/** The active session or link state changed in another tab/window. */
export function isAccountMismatch(error: unknown): boolean {
  return (
    error instanceof AccountHttpError &&
    error.status === 409 &&
    error.code === 'account_mismatch'
  );
}

export function errorCode(error: unknown): string | null {
  return error instanceof AccountHttpError ? error.code : null;
}

async function request(path: string, init: RequestInit): Promise<Response> {
  const response = await fetch('/api/' + path, {
    credentials: 'same-origin',
    ...init
  });
  if (!response.ok) {
    let code: string | null = null;
    try {
      const body = (await response.json()) as { error?: { code?: unknown } };
      code = typeof body.error?.code === 'string' ? body.error.code : null;
    } catch {
      code = null;
    }
    throw new AccountHttpError(response.status, code);
  }
  return response;
}

async function getJson<T>(path: string, signal?: AbortSignal): Promise<T> {
  const response = await request(path, { signal, cache: 'no-store' });
  return response.json() as Promise<T>;
}

export function loadMe(signal: AbortSignal): Promise<Me> {
  return getJson('me', signal);
}

/** Every Record of the linked game account: its ranked Runs of the last 8 days. */
export async function loadRuns(signal: AbortSignal): Promise<AccountRecord[]> {
  return (await getJson<{ runs: AccountRecord[] }>('runs', signal)).runs;
}

export async function loadRun(
  runId: string,
  signal: AbortSignal
): Promise<AccountRecord> {
  const body = await getJson<{ run: AccountRecord }>(
    `runs/${encodeURIComponent(runId)}`,
    signal
  );
  return body.run;
}

/** The Record's Run segment bytes (`application/x-bpp-run-v6`). */
export async function loadRunPayload(
  runId: string,
  signal: AbortSignal
): Promise<Uint8Array> {
  const response = await request(`runs/${encodeURIComponent(runId)}/payload`, {
    signal
  });
  return new Uint8Array(await response.arrayBuffer());
}

/** The Record's encounter-choice review as the server sends it; null when the Run has none. */
export async function loadRunReview(
  runId: string,
  signal: AbortSignal
): Promise<unknown> {
  try {
    return await getJson(`runs/${encodeURIComponent(runId)}/review`, signal);
  } catch (error) {
    if (error instanceof AccountHttpError && error.status === 404) return null;
    throw error;
  }
}

export type ReviewShare = { shareId: string; expiresAtMs: number };

/** Makes the Run's review public under a share id; the same Run keeps its id until it expires. */
export async function createRunReviewShare(
  runId: string
): Promise<ReviewShare> {
  const response = await request(
    `runs/${encodeURIComponent(runId)}/review/share`,
    { method: 'POST' }
  );
  const body = (await response.json()) as Partial<ReviewShare>;
  if (typeof body.shareId !== 'string' || body.shareId === '') {
    throw new AccountHttpError(response.status, 'invalid_response');
  }
  return {
    shareId: body.shareId,
    expiresAtMs: typeof body.expiresAtMs === 'number' ? body.expiresAtMs : 0
  };
}

/** A shared review as the server sends it, without sign-in; null when unknown or expired. */
export async function fetchSharedRunReview(
  shareId: string,
  signal: AbortSignal
): Promise<unknown> {
  try {
    return await getJson(
      `reviews/shared/${encodeURIComponent(shareId)}`,
      signal
    );
  } catch (error) {
    if (error instanceof AccountHttpError && error.status === 404) return null;
    throw error;
  }
}

/** The signed-in owner's lifetime title and badge counts; they outlive the 8-day Records. */
export type ReviewAchievements = {
  totalReviewed: number;
  titles: Partial<Record<ReviewTitleId, number>>;
  badges: Partial<Record<ReviewBadgeId, number>>;
};

function counts(
  value: unknown,
  allowedIds: readonly string[]
): Record<string, number> {
  if (typeof value !== 'object' || value === null || Array.isArray(value))
    return {};
  const allowed = new Set(allowedIds);
  return Object.fromEntries(
    Object.entries(value).filter(
      (entry): entry is [string, number] =>
        allowed.has(entry[0]) &&
        typeof entry[1] === 'number' &&
        Number.isInteger(entry[1]) &&
        entry[1] > 0
    )
  );
}

/** Null when the counts are unavailable; the page then offers the catalog alone. */
export async function loadReviewAchievements(
  signal?: AbortSignal
): Promise<ReviewAchievements | null> {
  let body: Partial<Record<keyof ReviewAchievements, unknown>>;
  try {
    body = await getJson('reviews/achievements', signal);
  } catch (error) {
    if (signal?.aborted) throw error;
    return null;
  }
  return {
    totalReviewed:
      typeof body.totalReviewed === 'number' && body.totalReviewed > 0
        ? Math.floor(body.totalReviewed)
        : 0,
    titles: counts(body.titles, REVIEW_TITLES),
    badges: counts(body.badges, REVIEW_BADGES)
  };
}

type PostPath =
  | 'register/start'
  | 'register/confirm'
  | 'login'
  | 'password/reset/start'
  | 'password/reset/confirm'
  | 'logout'
  | 'bind-code'
  | 'unlink'
  | 'account/delete';

export async function postAccount<T = unknown>(
  path: PostPath,
  data: Record<string, string | number | null> = {}
): Promise<T> {
  const response = await request(path, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(data)
  });
  const text = await response.text();
  return (text ? JSON.parse(text) : null) as T;
}
