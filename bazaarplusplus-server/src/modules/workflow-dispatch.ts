import { logError, logEvent } from '../observability';

export const WORKFLOW_DISPATCHES: Readonly<
  Record<string, { workflow: string; inputs: Record<string, string> }>
> = {
  '0 1 * * *': { workflow: 'analyzer.yml', inputs: {} },
  '0 12 * * *': { workflow: 'analyzer.yml', inputs: {} },
  '50 1 * * *': { workflow: 'daily-report.yml', inputs: { send: 'report' } }
};

const WORKFLOWS_URL =
  'https://api.github.com/repos/BazaarPlusPlus/BazaarPlusPlus/actions/workflows';

export async function dispatchWorkflow(
  token: string | undefined,
  dispatch: { workflow: string; inputs: Record<string, string> },
  scheduledAtMs: number
): Promise<void> {
  const fields = {
    workflow: dispatch.workflow,
    scheduled_at_ms: scheduledAtMs
  };
  if (!token) {
    logError('workflow.dispatch.failed', {
      ...fields,
      reason: 'GITHUB_DISPATCH_TOKEN is not set'
    });
    throw new Error('GITHUB_DISPATCH_TOKEN is not set');
  }
  let response: Response;
  try {
    response = await fetch(`${WORKFLOWS_URL}/${dispatch.workflow}/dispatches`, {
      method: 'POST',
      signal: AbortSignal.timeout(15_000),
      redirect: 'manual',
      headers: {
        accept: 'application/vnd.github+json',
        authorization: `Bearer ${token}`,
        'content-type': 'application/json',
        // GitHub rejects API requests without a User-Agent.
        'user-agent': 'bazaarplusplus-mod-api-v6'
      },
      body: JSON.stringify({ ref: 'master', inputs: dispatch.inputs })
    });
  } catch (error) {
    logError('workflow.dispatch.failed', {
      ...fields,
      reason: 'request failed'
    });
    throw error;
  }
  await response.body?.cancel().catch(() => undefined);
  if (!response.ok) {
    logError('workflow.dispatch.failed', {
      ...fields,
      status: response.status
    });
    throw new Error(`${dispatch.workflow} dispatch failed: ${response.status}`);
  }
  logEvent('workflow.dispatch', fields);
}
