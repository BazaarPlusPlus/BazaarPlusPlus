import { act, createElement } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import {
  afterEach,
  beforeEach,
  describe,
  expect,
  test,
  vi
} from 'vite-plus/test';

import { createSpaLocation } from '../src/app/router';
import { getSiteCopy } from '../src/content/site-copy';
import RunPage from '../src/features/runs/RunPage';

function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason?: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' }
  });
}

function requestUrl(input: RequestInfo | URL): string {
  if (typeof input === 'string') return input;
  return input instanceof URL ? input.toString() : input.url;
}

async function settle(rounds = 8): Promise<void> {
  if (rounds === 0) return;
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 0));
  });
  await settle(rounds - 1);
}

describe('RunPage parallel fetches', () => {
  let root: Root | null = null;
  let container: HTMLDivElement;

  beforeEach(() => {
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
    container = document.createElement('div');
    document.body.appendChild(container);
  });

  afterEach(async () => {
    if (root !== null) {
      await act(async () => {
        root?.unmount();
      });
      root = null;
    }
    container.remove();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  async function mountRunPage(runId = 'run-parallel-1') {
    window.history.replaceState({}, '', `/records/${runId}?lang=en`);
    const location = createSpaLocation().current();
    const queryClient = new QueryClient({
      defaultOptions: { queries: { retry: false } }
    });
    const replacePage = vi.fn();
    root = createRoot(container);
    await act(async () => {
      root!.render(
        createElement(
          QueryClientProvider,
          { client: queryClient },
          createElement(RunPage, { location, replacePage })
        )
      );
    });
    await settle(4);
    return { queryClient, replacePage };
  }

  test('starts summary, payload, and review fetches in parallel before summary resolves', async () => {
    const summaryGate = deferred<Response>();
    const payloadGate = deferred<Response>();
    const reviewGate = deferred<Response>();
    const requested: string[] = [];

    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = requestUrl(input);
        requested.push(url);
        if (url === '/api/runs/run-parallel-1') return summaryGate.promise;
        if (url === '/api/runs/run-parallel-1/payload')
          return payloadGate.promise;
        if (url === '/api/runs/run-parallel-1/review')
          return reviewGate.promise;
        return Promise.resolve(jsonResponse({}, 404));
      })
    );

    await mountRunPage('run-parallel-1');

    // All three requests must already be in flight while summary is still unresolved.
    expect(requested).toContain('/api/runs/run-parallel-1');
    expect(requested).toContain('/api/runs/run-parallel-1/payload');
    expect(requested).toContain('/api/runs/run-parallel-1/review');

    summaryGate.resolve(jsonResponse({ error: { code: 'not_found' } }, 404));
    payloadGate.resolve(jsonResponse({ error: { code: 'not_found' } }, 404));
    reviewGate.resolve(jsonResponse({ error: { code: 'not_found' } }, 404));
    await settle();
  });

  test('renders not-found cleanly without redirecting when run is missing or private (404)', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => jsonResponse({ error: { code: 'not_found' } }, 404))
    );

    const { replacePage } = await mountRunPage('missing-run');
    await settle();

    expect(replacePage).not.toHaveBeenCalled();
    expect(container.textContent).toContain(getSiteCopy('en').account.notFound);
  });

  test('redirects to login when any parallel request reports 401 unauthorized', async () => {
    const summaryGate = deferred<Response>();
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = requestUrl(input);
        if (url === '/api/runs/auth-run') return summaryGate.promise;
        return Promise.resolve(
          jsonResponse({ error: { code: 'unauthorized' } }, 401)
        );
      })
    );

    const { replacePage } = await mountRunPage('auth-run');
    await settle();

    expect(replacePage).toHaveBeenCalledWith('login');
    expect(container.innerHTML).toBe('');

    summaryGate.resolve(jsonResponse({ error: { code: 'unauthorized' } }, 401));
    await settle();
    expect(replacePage).toHaveBeenCalledTimes(1);
  });

  test('retries both summary and failed payload on transient 500 error', async () => {
    const counts = { summary: 0, payload: 0, review: 0 };
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = requestUrl(input);
        if (url === '/api/runs/retry-run') {
          counts.summary += 1;
          return jsonResponse({ error: { code: 'storage_unavailable' } }, 500);
        }
        if (url === '/api/runs/retry-run/payload') {
          counts.payload += 1;
          return jsonResponse({ error: { code: 'storage_unavailable' } }, 500);
        }
        if (url === '/api/runs/retry-run/review') {
          counts.review += 1;
          return jsonResponse({ error: { code: 'not_found' } }, 404);
        }
        return jsonResponse({}, 404);
      })
    );

    await mountRunPage('retry-run');
    await settle();
    expect(counts).toEqual({ summary: 1, payload: 1, review: 1 });

    const retryBtn = [...container.querySelectorAll('button')].find(
      (btn) => btn.textContent?.trim() === getSiteCopy('en').account.retry
    );
    expect(retryBtn).toBeDefined();
    await act(async () => {
      retryBtn!.click();
    });
    await settle();

    expect(counts.summary).toBe(2);
    expect(counts.payload).toBe(2);
  });
});
