export type FetchImpl = (url: string, init?: RequestInit) => Promise<Response>;

const githubApi = 'https://api.github.com';

function env(name: string): string | undefined {
  const value = process.env[name]?.trim();
  return value || undefined;
}

export function alertMarker(key: string): string {
  return `<!-- ops-alert:${key.replace(/[^A-Za-z0-9_.-]/g, '-')} -->`;
}

export function formatAlertBody(
  key: string,
  summary: string,
  details = ''
): string {
  return [
    alertMarker(key),
    `## Operations alert`,
    '',
    summary.trim(),
    details.trim() ? `\n${details.trim()}` : '',
    '',
    `Run: ${env('GITHUB_SERVER_URL') ?? 'https://github.com'}/${env('GITHUB_REPOSITORY') ?? 'BazaarPlusPlus/BazaarPlusPlus'}/actions/runs/${env('GITHUB_RUN_ID') ?? 'unknown'}`
  ].join('\n');
}

async function githubRequest(
  fetchImpl: FetchImpl,
  url: string,
  token: string,
  init: RequestInit = {}
): Promise<Response> {
  return fetchImpl(url, {
    ...init,
    headers: {
      accept: 'application/vnd.github+json',
      authorization: `Bearer ${token}`,
      'x-github-api-version': '2022-11-28',
      'content-type': 'application/json',
      ...(init.headers ?? {})
    }
  });
}

export interface AlertOptions {
  key: string;
  summary: string;
  details?: string;
  token?: string;
  repository?: string;
  fetchImpl?: FetchImpl;
  log?: (line: string) => void;
}

export async function upsertOpsAlert({
  key,
  summary,
  details = '',
  token = env('GITHUB_TOKEN') ?? env('GH_TOKEN'),
  repository = env('GITHUB_REPOSITORY'),
  fetchImpl = fetch,
  log = console.log
}: AlertOptions): Promise<'created' | 'updated' | 'skipped'> {
  if (!token || !repository) {
    log('Ops alert skipped: GITHUB_TOKEN and GITHUB_REPOSITORY are required');
    return 'skipped';
  }
  const marker = alertMarker(key);
  const body = formatAlertBody(key, summary, details);
  try {
    const list = await githubRequest(
      fetchImpl,
      `${githubApi}/repos/${repository}/issues?state=open&labels=ops-alert&per_page=100`,
      token
    );
    if (!list.ok)
      throw new Error(`GitHub issue search returned HTTP ${list.status}`);
    const issues = (await list.json()) as {
      number: number;
      body?: string;
      pull_request?: unknown;
    }[];
    const existing = issues.find(
      (issue) => !issue.pull_request && issue.body?.includes(marker)
    );
    if (existing) {
      const response = await githubRequest(
        fetchImpl,
        `${githubApi}/repos/${repository}/issues/${existing.number}`,
        token,
        {
          method: 'PATCH',
          body: JSON.stringify({ title: `Ops alert: ${key}`, body })
        }
      );
      if (!response.ok)
        throw new Error(`GitHub issue update returned HTTP ${response.status}`);
      log(`Updated ops-alert issue #${existing.number}`);
      return 'updated';
    }
    const response = await githubRequest(
      fetchImpl,
      `${githubApi}/repos/${repository}/issues`,
      token,
      {
        method: 'POST',
        body: JSON.stringify({
          title: `Ops alert: ${key}`,
          body,
          labels: ['ops-alert']
        })
      }
    );
    if (!response.ok)
      throw new Error(`GitHub issue create returned HTTP ${response.status}`);
    log('Created ops-alert issue');
    return 'created';
  } catch (error) {
    log(
      `WARNING: ops-alert GitHub request failed: ${error instanceof Error ? error.message : String(error)}`
    );
    return 'skipped';
  }
}

export async function sendOptionalQq(
  summary: string,
  fetchImpl: FetchImpl = fetch,
  log: (line: string) => void = console.log
): Promise<boolean> {
  const appId = env('QQ_BOT_APP_ID');
  const appSecret = env('QQ_BOT_APP_SECRET');
  const openid = env('QQ_TEST_OPENID') ?? env('QQ_BOT_TARGET_OPENID');
  if (!appId || !appSecret || !openid) {
    log(
      'QQ ops alert skipped: QQ credentials or target openid is not configured'
    );
    return false;
  }
  try {
    const auth = await fetchImpl('https://bots.qq.com/app/getAppAccessToken', {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ appId, clientSecret: appSecret })
    });
    const authBody = (await auth.json().catch(() => null)) as {
      access_token?: string;
    } | null;
    if (!auth.ok || !authBody?.access_token)
      throw new Error(`QQ access token returned HTTP ${auth.status}`);
    const response = await fetchImpl(
      `https://api.sgroup.qq.com/v2/groups/${openid}/messages`,
      {
        method: 'POST',
        headers: {
          authorization: `QQBot ${authBody.access_token}`,
          'content-type': 'application/json'
        },
        body: JSON.stringify({ content: summary.slice(0, 1000), msg_type: 0 })
      }
    );
    if (!response.ok) throw new Error(`QQ returned HTTP ${response.status}`);
    return true;
  } catch (error) {
    log(
      `WARNING: QQ ops alert failed: ${error instanceof Error ? error.message : String(error)}`
    );
    return false;
  }
}

if (import.meta.main) {
  const key =
    env('OPS_ALERT_KEY') ?? env('GITHUB_WORKFLOW') ?? 'workflow-failure';
  const summary =
    env('OPS_ALERT_SUMMARY') ??
    `Scheduled workflow failed: ${env('GITHUB_WORKFLOW') ?? 'unknown workflow'}`;
  const details =
    env('OPS_ALERT_DETAILS') ??
    `Workflow ${env('GITHUB_WORKFLOW') ?? 'unknown'} failed on attempt ${env('GITHUB_RUN_ATTEMPT') ?? 'unknown'}.`;
  const result = await upsertOpsAlert({ key, summary, details });
  await sendOptionalQq(summary);
  if (result === 'skipped' && env('GITHUB_TOKEN') && env('GITHUB_REPOSITORY'))
    process.exitCode = 1;
}
