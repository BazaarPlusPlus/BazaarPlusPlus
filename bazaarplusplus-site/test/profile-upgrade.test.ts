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
import ProfilePage from '../src/features/account/ProfilePage';

async function settle(rounds = 10) {
  if (rounds === 0) return;
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 0));
  });
  await settle(rounds - 1);
}

function requestUrl(input: RequestInfo | URL): string {
  if (typeof input === 'string') return input;
  return input instanceof URL ? input.toString() : input.url;
}

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' }
  });
}

describe('ProfilePage legacy UUID to Bazaar.Sdk upgrade flow', () => {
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

  async function mountProfile() {
    window.history.replaceState({}, '', '/account?lang=en');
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
          createElement(ProfilePage, { location, replacePage })
        )
      );
    });
    await settle();
    return { queryClient, replacePage };
  }

  function findButton(label: string): HTMLButtonElement {
    const buttons = [...container.querySelectorAll('button')];
    const match = buttons.find((btn) => btn.textContent?.trim() === label);
    if (!match) {
      throw new Error(
        `Button "${label}" not found. Available: ${buttons.map((b) => b.textContent?.trim()).join(', ')}`
      );
    }
    return match;
  }

  test('linked legacy account generates an upgrade bind code, preserves pending state across mixed-version /api/me responses, and completes without unlinking', async () => {
    const copy = getSiteCopy('en').account;
    let phase: 'legacy' | 'mixed-old-worker' | 'upgraded' = 'legacy';
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = requestUrl(input);
      if (url === '/api/me') {
        if (phase === 'upgraded') {
          return jsonResponse({
            email: 'legacy@example.com',
            game: {
              user_name: 'UpgradedPlayer',
              linked_at_ms: 1_785_628_800_000,
              can_upgrade_sdk: false
            }
          });
        }
        if (phase === 'mixed-old-worker') {
          // Older Worker response omits `can_upgrade_sdk`.
          return jsonResponse({
            email: 'legacy@example.com',
            game: {
              user_name: 'LegacyPlayer',
              linked_at_ms: 1_785_000_000_000
            }
          });
        }
        return jsonResponse({
          email: 'legacy@example.com',
          game: {
            user_name: 'LegacyPlayer',
            linked_at_ms: 1_785_000_000_000,
            can_upgrade_sdk: true
          }
        });
      }
      if (url === '/api/bind-code') {
        return jsonResponse({
          code: 'ABCD2345',
          expires_at_ms: Date.now() + 600_000
        });
      }
      throw new Error(`Unexpected fetch: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);

    await mountProfile();

    expect(container.textContent).toContain('LegacyPlayer');
    expect(container.textContent).toContain(copy.upgradeTitle);
    expect(container.textContent).toContain(copy.upgradeIntro);

    await act(async () => {
      findButton(copy.generateUpgradeCode).click();
    });
    await settle();

    expect(fetchMock).toHaveBeenCalledWith(
      '/api/bind-code',
      expect.objectContaining({ method: 'POST' })
    );
    expect(container.textContent).toContain('ABCD-2345');

    // Checking before the mod completes the bind reports upgradePending.
    await act(async () => {
      findButton(copy.checkUpgrade).click();
    });
    await settle();
    expect(container.textContent).toContain(copy.upgradePending);

    // A mixed-version older Worker response omitting `can_upgrade_sdk` must
    // NOT dismiss the active upgrade panel or mark the upgrade complete.
    phase = 'mixed-old-worker';
    await act(async () => {
      findButton(copy.checkUpgrade).click();
    });
    await settle();
    expect(container.textContent).toContain(copy.upgradeTitle);
    expect(container.textContent).toContain('ABCD-2345');
    expect(container.textContent).toContain(copy.upgradePending);

    // Once the mod binds the SDK account and /api/me explicitly reports
    // `can_upgrade_sdk: false`, the upgrade completes without calling /api/unlink.
    phase = 'upgraded';
    await act(async () => {
      findButton(copy.checkUpgrade).click();
    });
    await settle();

    expect(container.textContent).toContain('UpgradedPlayer');
    expect(container.textContent).not.toContain(copy.upgradeTitle);
    expect(container.textContent).not.toContain('ABCD-2345');
    expect(
      fetchMock.mock.calls.map(([input]) => requestUrl(input))
    ).not.toContain('/api/unlink');
  });

  test('already-upgraded account does not render the upgrade panel', async () => {
    const copy = getSiteCopy('en').account;
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = requestUrl(input);
        if (url === '/api/me') {
          return jsonResponse({
            email: 'sdk@example.com',
            game: {
              user_name: 'SdkPlayer',
              linked_at_ms: 1_785_628_800_000,
              can_upgrade_sdk: false
            }
          });
        }
        throw new Error(`Unexpected fetch: ${url}`);
      })
    );

    await mountProfile();

    expect(container.textContent).toContain('SdkPlayer');
    expect(container.textContent).not.toContain(copy.upgradeTitle);
    expect(container.textContent).not.toContain(copy.generateUpgradeCode);
  });
});
