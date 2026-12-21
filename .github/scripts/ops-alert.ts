export type FetchImpl = (url: string, init?: RequestInit) => Promise<Response>;

const githubApi = 'https://api.github.com';

function env(name: string): string | undefined {
  const value = process.env[name]?.trim();
  return value || undefined;
}

export function alertMarker(key: string): string {
  return `<!-- ops-alert:${key.replace(/[^A-Za-z0-9_.-]/g, '-')} -->`;
}

function runUrl(
  repository = env('GITHUB_REPOSITORY') ?? 'BazaarPlusPlus/BazaarPlusPlus'
): string {
  return `${env('GITHUB_SERVER_URL') ?? 'https://github.com'}/${repository}/actions/runs/${env('GITHUB_RUN_ID') ?? 'unknown'}`;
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
    `Run: ${runUrl()}`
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

async function openAlerts(
  key: string,
  issuesUrl: string,
  token: string,
  fetchImpl: FetchImpl
): Promise<number[]> {
  const marker = alertMarker(key);
  const matches: number[] = [];
  for (let page = 1; ; page++) {
    const list = await githubRequest(
      fetchImpl,
      `${issuesUrl}?state=open&labels=ops-alert&per_page=100&page=${page}`,
      token
    );
    if (!list.ok)
      throw new Error(`GitHub issue search returned HTTP ${list.status}`);
    const issues = (await list.json()) as {
      number: number;
      body?: string;
      pull_request?: unknown;
    }[];
    for (const issue of issues) {
      if (!issue.pull_request && issue.body?.includes(marker))
        matches.push(issue.number);
    }
    if (!list.headers.get('link')?.includes('rel="next"')) return matches;
  }
}

interface AlertTarget {
  key: string;
  token?: string;
  repository?: string;
  fetchImpl?: FetchImpl;
  log?: (line: string) => void;
}

export interface AlertOptions extends AlertTarget {
  summary: string;
  details?: string;
}

async function resolveOpsAlert({
  key,
  token = env('GITHUB_TOKEN') ?? env('GH_TOKEN'),
  repository = env('GITHUB_REPOSITORY'),
  fetchImpl = fetch,
  log = console.log
}: AlertTarget): Promise<void> {
  if (!token || !repository) {
    log(
      'Ops alert resolution skipped: GITHUB_TOKEN and GITHUB_REPOSITORY are required'
    );
    return;
  }
  const issuesUrl = `${githubApi}/repos/${repository}/issues`;
  let matches: number[];
  try {
    matches = await openAlerts(key, issuesUrl, token, fetchImpl);
  } catch (error) {
    log(
      `WARNING: ops-alert lookup failed: ${error instanceof Error ? error.message : String(error)}`
    );
    return;
  }
  const body = `${env('GITHUB_WORKFLOW') ?? key} recovered at ${new Date().toISOString()}. Run: ${runUrl(repository)}`;
  for (const number of matches) {
    try {
      const url = `${issuesUrl}/${number}`;
      const comment = await githubRequest(fetchImpl, `${url}/comments`, token, {
        method: 'POST',
        body: JSON.stringify({ body })
      });
      if (!comment.ok)
        throw new Error(
          `GitHub recovery comment returned HTTP ${comment.status}`
        );
      const close = await githubRequest(fetchImpl, url, token, {
        method: 'PATCH',
        body: JSON.stringify({ state: 'closed', state_reason: 'completed' })
      });
      if (!close.ok)
        throw new Error(`GitHub issue close returned HTTP ${close.status}`);
      log(`Resolved ops-alert issue #${number}`);
    } catch (error) {
      log(
        `WARNING: ops-alert resolution failed for #${number}: ${error instanceof Error ? error.message : String(error)}`
      );
    }
  }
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
  const body = formatAlertBody(key, summary, details);
  const issuesUrl = `${githubApi}/repos/${repository}/issues`;
  try {
    const [existing] = await openAlerts(key, issuesUrl, token, fetchImpl);
    if (existing) {
      const response = await githubRequest(
        fetchImpl,
        `${issuesUrl}/${existing}`,
        token,
        {
          method: 'PATCH',
          body: JSON.stringify({ title: `Ops alert: ${key}`, body })
        }
      );
      if (!response.ok)
        throw new Error(`GitHub issue update returned HTTP ${response.status}`);
      log(`Updated ops-alert issue #${existing}`);
      return 'updated';
    }
    const response = await githubRequest(fetchImpl, issuesUrl, token, {
      method: 'POST',
      body: JSON.stringify({
        title: `Ops alert: ${key}`,
        body,
        labels: ['ops-alert']
      })
    });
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

export async function runOpsAlert(
  args: string[],
  fetchImpl: FetchImpl = fetch,
  log: (line: string) => void = console.log
): Promise<number> {
  const key =
    env('OPS_ALERT_KEY') ?? env('GITHUB_WORKFLOW') ?? 'workflow-failure';
  if (args.includes('--resolve')) {
    await resolveOpsAlert({ key, fetchImpl, log });
    return 0;
  }
  const summary =
    env('OPS_ALERT_SUMMARY') ??
    `Scheduled workflow failed: ${env('GITHUB_WORKFLOW') ?? 'unknown workflow'}`;
  const details =
    env('OPS_ALERT_DETAILS') ??
    `Workflow ${env('GITHUB_WORKFLOW') ?? 'unknown'} failed on attempt ${env('GITHUB_RUN_ATTEMPT') ?? 'unknown'}.`;
  const result = await upsertOpsAlert({
    key,
    summary,
    details,
    fetchImpl,
    log
  });
  await sendOptionalQq(summary, fetchImpl, log);
  if (result === 'skipped' && env('GITHUB_TOKEN') && env('GITHUB_REPOSITORY'))
    return 1;
  return 0;
}

if (import.meta.main)
  process.exitCode = await runOpsAlert(process.argv.slice(2));
