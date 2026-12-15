import { act, createElement } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import {
  focusManager,
  onlineManager,
  QueryClient,
  QueryClientProvider
} from '@tanstack/react-query';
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
import RecordsPage from '../src/features/account/RecordsPage';
import { ACCOUNT_QUERY } from '../src/features/account/account-ui';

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
    HTMLDialogElement.prototype.showModal ??= function (
      this: HTMLDialogElement
    ) {
      this.setAttribute('open', '');
    };
    HTMLDialogElement.prototype.close ??= function (this: HTMLDialogElement) {
      this.removeAttribute('open');
    };
    container = document.createElement('div');
    document.body.appendChild(container);
  });

  afterEach(async () => {
    onlineManager.setOnline(true);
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

  test('switching BPP accounts on refetch discards the previous account upgrade code and upgrade state', async () => {
    const copy = getSiteCopy('en').account;
    let activeAccount: 'a' | 'b-legacy' | 'b-old-worker' = 'a';
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = requestUrl(input);
      if (url === '/api/me') {
        if (activeAccount === 'a') {
          return jsonResponse({
            email: 'alice@example.com',
            game: {
              user_name: 'AliceLegacy',
              linked_at_ms: 1_785_000_000_000,
              can_upgrade_sdk: true
            }
          });
        }
        if (activeAccount === 'b-legacy') {
          return jsonResponse({
            email: 'bob@example.com',
            game: {
              user_name: 'BobLegacy',
              linked_at_ms: 1_785_100_000_000,
              can_upgrade_sdk: true
            }
          });
        }
        return jsonResponse({
          email: 'carol@example.com',
          game: {
            user_name: 'CarolMixed',
            linked_at_ms: 1_785_200_000_000
          }
        });
      }
      if (url === '/api/bind-code') {
        return jsonResponse({
          code: 'AAAA2345',
          expires_at_ms: Date.now() + 600_000
        });
      }
      throw new Error(`Unexpected fetch: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);

    const { queryClient } = await mountProfile();
    queryClient.setQueryData(
      [...ACCOUNT_QUERY, 'runs'],
      [{ run_id: 'alice-secret-run', hero: 'Vanessa', ended_at_ms: 1 }]
    );
    queryClient.setQueryData([...ACCOUNT_QUERY, 'review-achievements'], {
      totalReviewed: 1,
      titles: { alice_title: 1 },
      badges: {}
    });
    await act(async () => {
      findButton(copy.generateUpgradeCode).click();
    });
    await settle();
    expect(container.textContent).toContain('AliceLegacy');
    expect(container.textContent).toContain('AAAA-2345');

    // Another tab switches the session to legacy account B and this tab refetches /api/me.
    // Account A's cached runs and achievements must be evicted, never retained for Account B.
    activeAccount = 'b-legacy';
    await act(async () => {
      await queryClient.refetchQueries({ queryKey: [...ACCOUNT_QUERY, 'me'] });
    });
    await settle();
    expect(container.textContent).toContain('BobLegacy');
    expect(container.textContent).toContain('bob@example.com');
    expect(container.textContent).not.toContain('AAAA-2345');
    expect(container.textContent).toContain(copy.generateUpgradeCode);
    expect(
      queryClient.getQueryData([...ACCOUNT_QUERY, 'runs'])
    ).toBeUndefined();
    expect(
      queryClient.getQueryData([...ACCOUNT_QUERY, 'review-achievements'])
    ).toBeUndefined();

    // Generate a code for Bob, then switch to Carol against a mixed-version Worker omitting `can_upgrade_sdk`.
    await act(async () => {
      findButton(copy.generateUpgradeCode).click();
    });
    await settle();
    expect(container.textContent).toContain('AAAA-2345');

    activeAccount = 'b-old-worker';
    await act(async () => {
      await queryClient.refetchQueries();
    });
    await settle();
    expect(container.textContent).toContain('CarolMixed');
    expect(container.textContent).toContain('carol@example.com');
    expect(container.textContent).not.toContain('AAAA-2345');
    expect(container.textContent).not.toContain(copy.upgradeTitle);
  });

  test('upgrading under the same email dismisses an open unlink confirmation dialog', async () => {
    const copy = getSiteCopy('en').account;
    let upgraded = false;
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = requestUrl(input);
      if (url === '/api/me') {
        return jsonResponse({
          email: 'same@example.com',
          game: upgraded
            ? {
                user_name: 'SameUpgraded',
                linked_at_ms: 1_785_628_800_000,
                can_upgrade_sdk: false
              }
            : {
                user_name: 'SameLegacy',
                linked_at_ms: 1_785_000_000_000,
                can_upgrade_sdk: true
              }
        });
      }
      throw new Error(`Unexpected fetch: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);

    const { queryClient } = await mountProfile();
    queryClient.setQueryData([...ACCOUNT_QUERY, 'runs'], []);
    queryClient.setQueryData([...ACCOUNT_QUERY, 'review-achievements'], {
      totalReviewed: 1,
      titles: { legacy_captain: 1 },
      badges: {}
    });
    expect(
      queryClient.getQueryState([...ACCOUNT_QUERY, 'runs'])?.isInvalidated
    ).toBe(false);
    expect(
      queryClient.getQueryState([...ACCOUNT_QUERY, 'review-achievements'])
        ?.isInvalidated
    ).toBe(false);

    await act(async () => {
      findButton(copy.unlink).click();
    });
    await settle();
    expect(container.querySelector('dialog')).not.toBeNull();

    // Same email completes the SDK upgrade in another tab and this tab refetches /api/me.
    upgraded = true;
    await act(async () => {
      await queryClient.refetchQueries({ queryKey: [...ACCOUNT_QUERY, 'me'] });
    });
    await settle();

    expect(container.textContent).toContain('SameUpgraded');
    expect(container.querySelector('dialog')).toBeNull();
    expect(
      queryClient.getQueryState([...ACCOUNT_QUERY, 'runs'])?.isInvalidated
    ).toBe(true);
    expect(
      queryClient.getQueryState([...ACCOUNT_QUERY, 'review-achievements'])
        ?.isInvalidated
    ).toBe(true);
    expect(
      fetchMock.mock.calls.map(([input]) => requestUrl(input))
    ).not.toContain('/api/unlink');
  });

  test('navigating directly to RecordsPage after an upgrade invalidates cached achievements', async () => {
    const queryClient = new QueryClient({
      defaultOptions: { queries: { retry: false } }
    });
    // Pre-upgrade cached state from earlier in the session.
    queryClient.setQueryData([...ACCOUNT_QUERY, 'me'], {
      email: 'records-first@example.com',
      game: {
        user_name: 'LegacyPlayer',
        linked_at_ms: 1_785_000_000_000,
        can_upgrade_sdk: true
      }
    });
    queryClient.setQueryData([...ACCOUNT_QUERY, 'review-achievements'], {
      totalReviewed: 1,
      titles: { legacy_captain: 1 },
      badges: {}
    });

    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = requestUrl(input);
      if (url === '/api/me') {
        return jsonResponse({
          email: 'records-first@example.com',
          game: {
            user_name: 'UpgradedPlayer',
            linked_at_ms: 1_785_628_800_000,
            can_upgrade_sdk: false
          }
        });
      }
      if (url === '/api/runs') {
        return jsonResponse({ runs: [] });
      }
      if (url === '/api/reviews/achievements') {
        return jsonResponse({
          totalReviewed: 2,
          titles: { legacy_captain: 1, sdk_master: 1 },
          badges: {}
        });
      }
      throw new Error(`Unexpected fetch: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);

    window.history.replaceState({}, '', '/records?lang=en');
    const location = createSpaLocation().current();
    root = createRoot(container);
    await act(async () => {
      root!.render(
        createElement(
          QueryClientProvider,
          { client: queryClient },
          createElement(RecordsPage, { location, replacePage: vi.fn() })
        )
      );
    });
    await settle();

    expect(
      queryClient.getQueryState([...ACCOUNT_QUERY, 'review-achievements'])
        ?.isInvalidated
    ).toBe(true);
  });

  test('failed /api/me refresh hides previous account upgrade code and actions until retry recovers', async () => {
    const copy = getSiteCopy('en').account;
    let phase: 'alice' | 'error' | 'bob' = 'alice';
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = requestUrl(input);
      if (url === '/api/me') {
        if (phase === 'alice') {
          return jsonResponse({
            email: 'alice@example.com',
            game: {
              user_name: 'AliceLegacy',
              linked_at_ms: 1_785_000_000_000,
              can_upgrade_sdk: true
            }
          });
        }
        if (phase === 'error') {
          return jsonResponse({ error: 'service_unavailable' }, 503);
        }
        return jsonResponse({
          email: 'bob@example.com',
          game: {
            user_name: 'BobLegacy',
            linked_at_ms: 1_785_100_000_000,
            can_upgrade_sdk: true
          }
        });
      }
      if (url === '/api/bind-code') {
        return jsonResponse({
          code: 'AAAA2345',
          expires_at_ms: Date.now() + 600_000
        });
      }
      throw new Error(`Unexpected fetch: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);

    const { queryClient } = await mountProfile();
    queryClient.setQueryData(
      [...ACCOUNT_QUERY, 'runs'],
      [{ run_id: 'alice-secret-run', hero: 'Vanessa', ended_at_ms: 1 }]
    );
    queryClient.setQueryData([...ACCOUNT_QUERY, 'review-achievements'], {
      totalReviewed: 1,
      titles: { alice_title: 1 },
      badges: {}
    });

    await act(async () => {
      findButton(copy.generateUpgradeCode).click();
    });
    await settle();
    expect(container.textContent).toContain('AliceLegacy');
    expect(container.textContent).toContain('AAAA-2345');

    // Another tab switches accounts, and this tab's /api/me refresh fails with 503.
    // The stale account card, upgrade code, and interactive actions must all hide.
    phase = 'error';
    await act(async () => {
      await queryClient.refetchQueries({ queryKey: [...ACCOUNT_QUERY, 'me'] });
    });
    await settle();

    expect(container.textContent).toContain(copy.loadError);
    expect(container.textContent).not.toContain('AAAA-2345');
    expect(container.textContent).not.toContain('AliceLegacy');
    expect(container.textContent).not.toContain('alice@example.com');
    const visibleButtons = [...container.querySelectorAll('button')].map(
      (btn) => btn.textContent?.trim()
    );
    expect(visibleButtons).toEqual([copy.retry]);

    // Retrying once /api/me recovers with Account B renders Bob cleanly, keeps
    // Alice's upgrade code gone, and evicts Alice's cached dependent queries.
    phase = 'bob';
    await act(async () => {
      findButton(copy.retry).click();
    });
    await settle();

    expect(container.textContent).not.toContain(copy.loadError);
    expect(container.textContent).toContain('BobLegacy');
    expect(container.textContent).toContain('bob@example.com');
    expect(container.textContent).not.toContain('AAAA-2345');
    expect(container.textContent).toContain(copy.generateUpgradeCode);
    expect(
      queryClient.getQueryData([...ACCOUNT_QUERY, 'runs'])
    ).toBeUndefined();
    expect(
      queryClient.getQueryData([...ACCOUNT_QUERY, 'review-achievements'])
    ).toBeUndefined();
  });

  test('pending /api/me revalidation hides sensitive account controls until settled and preserves panel state for the same account', async () => {
    const copy = getSiteCopy('en').account;
    let deferredMe: ((response: Response) => void) | null = null;
    let nextCode = 'AAAA2345';
    let meCalls = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = requestUrl(input);
      if (url === '/api/me') {
        meCalls++;
        if (meCalls === 1) {
          return jsonResponse({
            email: 'alice@example.com',
            game: {
              user_name: 'AliceLegacy',
              linked_at_ms: 1_785_000_000_000,
              can_upgrade_sdk: true
            }
          });
        }
        return await new Promise<Response>((resolve) => {
          deferredMe = resolve;
        });
      }
      if (url === '/api/bind-code') {
        return jsonResponse({
          code: nextCode,
          expires_at_ms: Date.now() + 600_000
        });
      }
      throw new Error(`Unexpected fetch: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);

    const { queryClient } = await mountProfile();
    queryClient.setQueryData(
      [...ACCOUNT_QUERY, 'runs'],
      [{ run_id: 'alice-secret-run', hero: 'Vanessa', ended_at_ms: 1 }]
    );
    queryClient.setQueryData([...ACCOUNT_QUERY, 'review-achievements'], {
      totalReviewed: 1,
      titles: { alice_title: 1 },
      badges: {}
    });

    await act(async () => {
      findButton(copy.generateUpgradeCode).click();
    });
    await settle();
    expect(container.textContent).toContain('AliceLegacy');
    expect(container.textContent).toContain('AAAA-2345');

    // Start a deferred /api/me revalidation (simulating focus refresh after another tab switched to Bob).
    let pendingRefetch: Promise<void>;
    await act(async () => {
      pendingRefetch = queryClient.refetchQueries({
        queryKey: [...ACCOUNT_QUERY, 'me']
      });
    });
    await settle();
    expect(deferredMe).not.toBeNull();

    // While /api/me is pending, sensitive account details, upgrade code, and all mutation controls are hidden.
    expect(container.textContent).toContain(copy.loading);
    expect(container.textContent).not.toContain('AliceLegacy');
    expect(container.textContent).not.toContain('alice@example.com');
    expect(container.textContent).not.toContain('AAAA-2345');
    expect(container.querySelectorAll('button')).toHaveLength(0);

    // Resolve with Bob: Bob loads cleanly, Alice's code and caches are evicted.
    const resolveToBob = deferredMe!;
    deferredMe = null;
    await act(async () => {
      resolveToBob(
        jsonResponse({
          email: 'bob@example.com',
          game: {
            user_name: 'BobLegacy',
            linked_at_ms: 1_785_100_000_000,
            can_upgrade_sdk: true
          }
        })
      );
      await pendingRefetch!;
    });
    await settle();

    expect(container.textContent).not.toContain(copy.loading);
    expect(container.textContent).toContain('BobLegacy');
    expect(container.textContent).toContain('bob@example.com');
    expect(container.textContent).not.toContain('AAAA-2345');
    expect(
      queryClient.getQueryData([...ACCOUNT_QUERY, 'runs'])
    ).toBeUndefined();
    expect(
      queryClient.getQueryData([...ACCOUNT_QUERY, 'review-achievements'])
    ).toBeUndefined();

    // Bob generates his own upgrade code.
    nextCode = 'BBBB6789';
    await act(async () => {
      findButton(copy.generateUpgradeCode).click();
    });
    await settle();
    expect(container.textContent).toContain('BBBB-6789');

    // Another deferred /api/me revalidation returns the SAME account (Bob still legacy):
    // hidden during flight, then Bob's upgrade code panel state is preserved intact.
    await act(async () => {
      pendingRefetch = queryClient.refetchQueries({
        queryKey: [...ACCOUNT_QUERY, 'me']
      });
    });
    await settle();
    expect(deferredMe).not.toBeNull();
    expect(container.textContent).toContain(copy.loading);
    expect(container.textContent).not.toContain('BBBB-6789');
    expect(container.querySelectorAll('button')).toHaveLength(0);

    const resolveSameBob = deferredMe!;
    deferredMe = null;
    await act(async () => {
      resolveSameBob(
        jsonResponse({
          email: 'bob@example.com',
          game: {
            user_name: 'BobLegacy',
            linked_at_ms: 1_785_100_000_000,
            can_upgrade_sdk: true
          }
        })
      );
      await pendingRefetch!;
    });
    await settle();

    expect(container.textContent).not.toContain(copy.loading);
    expect(container.textContent).toContain('BobLegacy');
    expect(container.textContent).toContain('BBBB-6789');
  });

  test('offline paused /api/me focus refresh hides upgrade code and controls until reconnect settles', async () => {
    const copy = getSiteCopy('en').account;
    let activeAccount: 'alice' | 'bob' = 'alice';
    let nextCode = 'AAAA2345';
    let meCalls = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = requestUrl(input);
      if (url === '/api/me') {
        meCalls++;
        if (activeAccount === 'alice') {
          return jsonResponse({
            email: 'alice@example.com',
            game: {
              user_name: 'AliceLegacy',
              linked_at_ms: 1_785_000_000_000,
              can_upgrade_sdk: true
            }
          });
        }
        return jsonResponse({
          email: 'bob@example.com',
          game: {
            user_name: 'BobLegacy',
            linked_at_ms: 1_785_100_000_000,
            can_upgrade_sdk: true
          }
        });
      }
      if (url === '/api/bind-code') {
        return jsonResponse({
          code: nextCode,
          expires_at_ms: Date.now() + 600_000
        });
      }
      throw new Error(`Unexpected fetch: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);

    const { queryClient } = await mountProfile();
    queryClient.setQueryData(
      [...ACCOUNT_QUERY, 'runs'],
      [{ run_id: 'alice-secret-run', hero: 'Vanessa', ended_at_ms: 1 }]
    );
    queryClient.setQueryData([...ACCOUNT_QUERY, 'review-achievements'], {
      totalReviewed: 1,
      titles: { alice_title: 1 },
      badges: {}
    });

    await act(async () => {
      findButton(copy.generateUpgradeCode).click();
    });
    await settle();
    expect(container.textContent).toContain('AliceLegacy');
    expect(container.textContent).toContain('AAAA-2345');
    expect(meCalls).toBe(1);

    // Go offline, switch accounts in another tab, and return focus to this tab.
    // TanStack Query pauses the /api/me refresh (fetchStatus === 'paused').
    activeAccount = 'bob';
    await act(async () => {
      onlineManager.setOnline(false);
      focusManager.setFocused(false);
      focusManager.setFocused(true);
    });
    await settle();

    expect(
      queryClient.getQueryState([...ACCOUNT_QUERY, 'me'])?.fetchStatus
    ).toBe('paused');
    expect(meCalls).toBe(1);
    expect(container.textContent).toContain(copy.loading);
    expect(container.textContent).not.toContain('AliceLegacy');
    expect(container.textContent).not.toContain('alice@example.com');
    expect(container.textContent).not.toContain('AAAA-2345');
    expect(container.querySelectorAll('button')).toHaveLength(0);

    // Reconnecting resumes /api/me, loads Bob cleanly, discards Alice's code, and evicts Alice's caches.
    await act(async () => {
      onlineManager.setOnline(true);
    });
    await settle();

    expect(meCalls).toBe(2);
    expect(
      queryClient.getQueryState([...ACCOUNT_QUERY, 'me'])?.fetchStatus
    ).toBe('idle');
    expect(container.textContent).not.toContain(copy.loading);
    expect(container.textContent).toContain('BobLegacy');
    expect(container.textContent).toContain('bob@example.com');
    expect(container.textContent).not.toContain('AAAA-2345');
    expect(
      queryClient.getQueryData([...ACCOUNT_QUERY, 'runs'])
    ).toBeUndefined();
    expect(
      queryClient.getQueryData([...ACCOUNT_QUERY, 'review-achievements'])
    ).toBeUndefined();

    // Generate a code for Bob, pause offline on focus, and reconnect to the same account:
    // Bob's upgrade code stays hidden while paused and is preserved once revalidation confirms Bob.
    nextCode = 'BBBB6789';
    await act(async () => {
      findButton(copy.generateUpgradeCode).click();
    });
    await settle();
    expect(container.textContent).toContain('BBBB-6789');

    await act(async () => {
      onlineManager.setOnline(false);
      focusManager.setFocused(false);
      focusManager.setFocused(true);
    });
    await settle();

    expect(
      queryClient.getQueryState([...ACCOUNT_QUERY, 'me'])?.fetchStatus
    ).toBe('paused');
    expect(container.textContent).toContain(copy.loading);
    expect(container.textContent).not.toContain('BBBB-6789');
    expect(container.querySelectorAll('button')).toHaveLength(0);

    await act(async () => {
      onlineManager.setOnline(true);
    });
    await settle();

    expect(meCalls).toBe(3);
    expect(container.textContent).not.toContain(copy.loading);
    expect(container.textContent).toContain('BobLegacy');
    expect(container.textContent).toContain('BBBB-6789');
  });

  test('offline generate and unlink mutations reject immediately and never replay against a different account on reconnect', async () => {
    const copy = getSiteCopy('en').account;
    let activeAccount: 'alice' | 'bob' = 'alice';
    const postCalls: Array<{ url: string; account: 'alice' | 'bob' }> = [];
    const fetchMock = vi.fn(
      async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = requestUrl(input);
        const method = init?.method ?? 'GET';
        if (method === 'POST') {
          postCalls.push({ url, account: activeAccount });
        }
        if (url === '/api/me') {
          if (activeAccount === 'alice') {
            return jsonResponse({
              email: 'alice@example.com',
              game: {
                user_name: 'AliceLegacy',
                linked_at_ms: 1_785_000_000_000,
                can_upgrade_sdk: true
              }
            });
          }
          return jsonResponse({
            email: 'bob@example.com',
            game: {
              user_name: 'BobLegacy',
              linked_at_ms: 1_785_100_000_000,
              can_upgrade_sdk: true
            }
          });
        }
        throw new Error(`Unexpected fetch: ${method} ${url}`);
      }
    );
    vi.stubGlobal('fetch', fetchMock);

    await mountProfile();
    expect(container.textContent).toContain('AliceLegacy');

    // Go offline and attempt BOTH Generate upgrade code and Unlink confirmation.
    // Neither mutation may be queued or send any POST request.
    await act(async () => {
      onlineManager.setOnline(false);
    });
    await settle();

    await act(async () => {
      findButton(copy.generateUpgradeCode).click();
    });
    await settle();
    expect(container.textContent).toContain(copy.errors.request_failed);
    expect(postCalls).toEqual([]);

    await act(async () => {
      findButton(copy.unlink).click();
    });
    await settle();
    const dialog = container.querySelector('dialog');
    expect(dialog).not.toBeNull();
    const confirmUnlinkBtn = [...dialog!.querySelectorAll('button')].find(
      (btn) => btn.textContent?.trim() === copy.unlink
    );
    expect(confirmUnlinkBtn).toBeDefined();
    await act(async () => {
      confirmUnlinkBtn!.click();
    });
    await settle();
    expect(dialog!.textContent).toContain(copy.errors.request_failed);
    expect(postCalls).toEqual([]);

    // Another tab switches the session to Bob and focus refresh pauses while offline.
    activeAccount = 'bob';
    await act(async () => {
      focusManager.setFocused(false);
      focusManager.setFocused(true);
    });
    await settle();
    expect(container.textContent).toContain(copy.loading);
    expect(container.querySelectorAll('button')).toHaveLength(0);

    // Reconnecting loads Bob cleanly with ZERO replayed POST requests against Bob.
    await act(async () => {
      onlineManager.setOnline(true);
    });
    await settle();

    expect(container.textContent).toContain('BobLegacy');
    expect(container.textContent).toContain('bob@example.com');
    expect(postCalls).toEqual([]);
  });

  test('visible-window focus triggers /api/me revalidation and expected-identity mismatch guards reject cross-account mutations before syncing', async () => {
    const copy = getSiteCopy('en').account;
    let activeSession = {
      email: 'alice@example.com',
      userName: 'AliceLegacy',
      linkedAtMs: 1_785_000_000_000
    };
    const appliedMutations: Array<{ url: string; email: string }> = [];
    const seenPayloads: Array<{ url: string; body: Record<string, unknown> }> =
      [];

    const fetchMock = vi.fn(
      async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = requestUrl(input);
        if (url === '/api/me') {
          return jsonResponse({
            email: activeSession.email,
            game: {
              user_name: activeSession.userName,
              linked_at_ms: activeSession.linkedAtMs,
              can_upgrade_sdk: true
            }
          });
        }
        if (url === '/api/bind-code' || url === '/api/unlink') {
          const rawBody = typeof init?.body === 'string' ? init.body : '{}';
          const body = JSON.parse(rawBody) as Record<string, unknown>;
          seenPayloads.push({ url, body });
          if (
            body.expected_email !== activeSession.email ||
            body.expected_linked_at_ms !== activeSession.linkedAtMs
          ) {
            return jsonResponse(
              {
                error: {
                  code: 'account_mismatch',
                  message: 'Signed-in account changed',
                  retryable: false,
                  request_id: 'req-mismatch'
                }
              },
              409
            );
          }
          appliedMutations.push({ url, email: activeSession.email });
          if (url === '/api/bind-code') {
            return jsonResponse({
              code: 'BBBB6789',
              expires_at_ms: Date.now() + 600_000
            });
          }
          return jsonResponse({ ok: true });
        }
        throw new Error(`Unexpected fetch: ${url}`);
      }
    );
    vi.stubGlobal('fetch', fetchMock);

    const { queryClient } = await mountProfile();
    queryClient.setQueryData(
      [...ACCOUNT_QUERY, 'runs'],
      [{ run_id: 'alice-visible-run', hero: 'Vanessa', ended_at_ms: 1 }]
    );
    expect(container.textContent).toContain('AliceLegacy');

    // Scenario 1: Another visible window switches to Bob and the user directly clicks
    // Generate upgrade code BEFORE any focus or visibilitychange event fires.
    activeSession = {
      email: 'bob@example.com',
      userName: 'BobLegacy',
      linkedAtMs: 1_785_100_000_000
    };
    await act(async () => {
      findButton(copy.generateUpgradeCode).click();
    });
    await settle();

    expect(seenPayloads[0]).toEqual({
      url: '/api/bind-code',
      body: {
        expected_email: 'alice@example.com',
        expected_linked_at_ms: 1_785_000_000_000
      }
    });
    expect(appliedMutations).toEqual([]);
    expect(container.textContent).not.toContain('BBBB-6789');
    expect(container.textContent).toContain('BobLegacy');
    expect(container.textContent).toContain('bob@example.com');
    expect(
      queryClient.getQueryData([...ACCOUNT_QUERY, 'runs'])
    ).toBeUndefined();

    // Scenario 2: Bob opens Unlink, another visible window switches to Carol WITHOUT
    // focus/visibilitychange, and the user confirms Unlink -> server rejects 409 and UI syncs to Carol.
    await act(async () => {
      findButton(copy.unlink).click();
    });
    await settle();
    const dialog = container.querySelector('dialog');
    expect(dialog).not.toBeNull();

    activeSession = {
      email: 'carol@example.com',
      userName: 'CarolLegacy',
      linkedAtMs: 1_785_200_000_000
    };
    const confirmUnlinkBtn = [...dialog!.querySelectorAll('button')].find(
      (btn) => btn.textContent?.trim() === copy.unlink
    );
    await act(async () => {
      confirmUnlinkBtn!.click();
    });
    await settle();

    expect(seenPayloads[1]).toEqual({
      url: '/api/unlink',
      body: {
        expected_email: 'bob@example.com',
        expected_linked_at_ms: 1_785_100_000_000
      }
    });
    expect(appliedMutations).toEqual([]);
    expect(container.querySelector('dialog')).toBeNull();
    expect(container.textContent).toContain('CarolLegacy');
    expect(container.textContent).toContain('carol@example.com');

    // Scenario 3: Another visible window switches to Dave and returning window focus
    // (without visibilitychange) refreshes /api/me automatically.
    activeSession = {
      email: 'dave@example.com',
      userName: 'DaveLegacy',
      linkedAtMs: 1_785_300_000_000
    };
    await act(async () => {
      window.dispatchEvent(new Event('focus'));
    });
    await settle();

    expect(container.textContent).toContain('DaveLegacy');
    expect(container.textContent).toContain('dave@example.com');
  });

  test('focus revalidation cancels an in-flight /api/me check so a delayed prior-session response cannot restore the old upgrade code', async () => {
    const copy = getSiteCopy('en').account;
    let resolveDelayedAlice: ((response: Response) => void) | null = null;
    let resolveBob: ((response: Response) => void) | null = null;
    let meCalls = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = requestUrl(input);
      if (url === '/api/me') {
        meCalls++;
        if (meCalls === 1) {
          return jsonResponse({
            email: 'alice@example.com',
            game: {
              user_name: 'AliceLegacy',
              linked_at_ms: 1_785_000_000_000,
              can_upgrade_sdk: true
            }
          });
        }
        if (meCalls === 2) {
          // Delayed response from Alice's Check upgrade status (ignores AbortSignal).
          return await new Promise<Response>((resolve) => {
            resolveDelayedAlice = resolve;
          });
        }
        // Third /api/me request started after session switched to Bob.
        return await new Promise<Response>((resolve) => {
          resolveBob = resolve;
        });
      }
      if (url === '/api/bind-code') {
        return jsonResponse({
          code: 'AAAA2345',
          expires_at_ms: Date.now() + 600_000
        });
      }
      throw new Error(`Unexpected fetch: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);

    const { queryClient } = await mountProfile();
    queryClient.setQueryData(
      [...ACCOUNT_QUERY, 'runs'],
      [{ run_id: 'alice-delayed-run', hero: 'Vanessa', ended_at_ms: 1 }]
    );

    // 1. Alice generates an upgrade code and clicks Check upgrade status (starts delayed /api/me #2).
    await act(async () => {
      findButton(copy.generateUpgradeCode).click();
    });
    await settle();
    expect(container.textContent).toContain('AAAA-2345');

    await act(async () => {
      findButton(copy.checkUpgrade).click();
    });
    await settle();
    expect(meCalls).toBe(2);
    expect(resolveDelayedAlice).not.toBeNull();
    expect(container.textContent).toContain(copy.loading);
    expect(container.textContent).not.toContain('AAAA-2345');

    // 2. Session switches to Bob and window focus restarts /api/me with cancelRefetch: true (#3).
    await act(async () => {
      window.dispatchEvent(new Event('focus'));
    });
    await settle();
    expect(meCalls).toBe(3);
    expect(resolveBob).not.toBeNull();

    // 3. Alice's delayed response (#2) resolves BEFORE Bob's (#3): must NOT restore Alice's UI or code.
    await act(async () => {
      resolveDelayedAlice!(
        jsonResponse({
          email: 'alice@example.com',
          game: {
            user_name: 'AliceLegacy',
            linked_at_ms: 1_785_000_000_000,
            can_upgrade_sdk: true
          }
        })
      );
    });
    await settle();

    expect(container.textContent).toContain(copy.loading);
    expect(container.textContent).not.toContain('AliceLegacy');
    expect(container.textContent).not.toContain('alice@example.com');
    expect(container.textContent).not.toContain('AAAA-2345');
    expect(container.querySelectorAll('button')).toHaveLength(0);

    // 4. Bob's replacement /api/me (#3) resolves: Bob displays cleanly and Alice's code & cache are evicted.
    await act(async () => {
      resolveBob!(
        jsonResponse({
          email: 'bob@example.com',
          game: {
            user_name: 'BobLegacy',
            linked_at_ms: 1_785_100_000_000,
            can_upgrade_sdk: true
          }
        })
      );
    });
    await settle();

    expect(container.textContent).toContain('BobLegacy');
    expect(container.textContent).toContain('bob@example.com');
    expect(container.textContent).not.toContain('AliceLegacy');
    expect(container.textContent).not.toContain('alice@example.com');
    expect(container.textContent).not.toContain('AAAA-2345');
    expect(
      queryClient.getQueryData([...ACCOUNT_QUERY, 'runs'])
    ).toBeUndefined();
  });

  test('focus revalidation cancels an in-flight cold-cache initial /api/me request so a delayed prior-session response cannot populate the page', async () => {
    const copy = getSiteCopy('en').account;
    let resolveDelayedAlice: ((response: Response) => void) | null = null;
    let resolveBob: ((response: Response) => void) | null = null;
    let firstSignal: AbortSignal | undefined;
    let meCalls = 0;
    const fetchMock = vi.fn(
      async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = requestUrl(input);
        if (url === '/api/me') {
          meCalls++;
          if (meCalls === 1) {
            firstSignal = init?.signal ?? undefined;
            // Delayed cold-cache initial /api/me for Alice (ignores AbortSignal).
            return await new Promise<Response>((resolve) => {
              resolveDelayedAlice = resolve;
            });
          }
          // Replacement /api/me started on focus after session switched to Bob.
          return await new Promise<Response>((resolve) => {
            resolveBob = resolve;
          });
        }
        throw new Error(`Unexpected fetch: ${url}`);
      }
    );
    vi.stubGlobal('fetch', fetchMock);

    // Mount ProfilePage with an empty query cache while initial /api/me (#1) stays pending.
    window.history.replaceState({}, '', '/account?lang=en');
    const location = createSpaLocation().current();
    const queryClient = new QueryClient({
      defaultOptions: { queries: { retry: false } }
    });
    root = createRoot(container);
    await act(async () => {
      root!.render(
        createElement(
          QueryClientProvider,
          { client: queryClient },
          createElement(ProfilePage, { location, replacePage: vi.fn() })
        )
      );
    });
    await settle();

    expect(meCalls).toBe(1);
    expect(resolveDelayedAlice).not.toBeNull();
    expect(firstSignal?.aborted).toBe(false);
    expect(container.textContent).toContain(copy.loading);

    // Session switches to Bob and the window receives focus (also test consecutive visibility+focus dedup).
    await act(async () => {
      focusManager.setFocused(false);
      focusManager.setFocused(true);
      window.dispatchEvent(new Event('focus'));
    });
    await settle();

    expect(firstSignal?.aborted).toBe(true);
    expect(meCalls).toBe(2);
    expect(resolveBob).not.toBeNull();

    // Alice's delayed initial response (#1) resolves BEFORE Bob's (#2):
    // must NOT populate Alice's email, game username, upgrade panel, or controls.
    await act(async () => {
      resolveDelayedAlice!(
        jsonResponse({
          email: 'alice@example.com',
          game: {
            user_name: 'AliceLegacy',
            linked_at_ms: 1_785_000_000_000,
            can_upgrade_sdk: true
          }
        })
      );
    });
    await settle();

    expect(container.textContent).toContain(copy.loading);
    expect(container.textContent).not.toContain('AliceLegacy');
    expect(container.textContent).not.toContain('alice@example.com');
    expect(container.querySelectorAll('button')).toHaveLength(0);

    // Bob's replacement /api/me (#2) resolves: Bob displays cleanly.
    await act(async () => {
      resolveBob!(
        jsonResponse({
          email: 'bob@example.com',
          game: {
            user_name: 'BobLegacy',
            linked_at_ms: 1_785_100_000_000,
            can_upgrade_sdk: true
          }
        })
      );
    });
    await settle();

    expect(container.textContent).not.toContain(copy.loading);
    expect(container.textContent).toContain('BobLegacy');
    expect(container.textContent).toContain('bob@example.com');
    expect(container.textContent).not.toContain('AliceLegacy');
    expect(container.textContent).not.toContain('alice@example.com');
  });
});
