import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { act, createElement } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import {
  afterEach,
  beforeEach,
  describe,
  expect,
  test,
  vi
} from 'vite-plus/test';
import aliases from '../../bazaarplusplus-analyzer/contracts/v6/hero-aliases.json';
import { catalogVersions } from '@bazaarplusplus/ui/catalog';
import type {
  CardDefinition,
  EncounterDefinition
} from '@bazaarplusplus/ui/game';

import { createSpaLocation } from '../src/app/router';
import CodexPage, {
  CODEX_SEARCH_SYNC_MS
} from '../src/features/codex/CodexPage';
import {
  CODEX_HEROES,
  DEFAULT_CODEX_QUERY,
  buildCodexSearch,
  filterIndexedCards,
  filterIndexedEncounters,
  indexCodexCards,
  indexCodexEncounters,
  parseCodexQuery
} from '../src/features/codex/codex-model';

vi.mock('../src/features/codex/codex-model', { spy: true });

describe('codex query serialization', () => {
  test('parses defaults and omits default fields while keeping lang', () => {
    expect(parseCodexQuery('')).toEqual(DEFAULT_CODEX_QUERY);
    expect(
      parseCodexQuery('?tab=monsters&q=pyro&level=7&tier=Bronze&all=1')
    ).toEqual({
      tab: 'monsters',
      q: 'pyro',
      hero: 'all',
      tier: 'Bronze',
      size: 'all',
      level: '7',
      subKind: 'all',
      showAll: true
    });
    expect(
      buildCodexSearch('?lang=en', {
        ...DEFAULT_CODEX_QUERY,
        tab: 'trainers',
        hero: 'Vanessa',
        q: '  Adira '
      })
    ).toBe('?lang=en&tab=trainers&q=Adira&hero=Vanessa');
  });

  test('resolves the analyzer v6 hero aliases in shared Codex links', () => {
    expect(aliases.schema_version).toBe(1);
    expect(Object.keys(aliases.aliases).length).toBeGreaterThan(0);
    for (const [alias, id] of Object.entries(aliases.aliases)) {
      expect(CODEX_HEROES).toContain(id);
      expect(CODEX_HEROES).not.toContain(alias);
      for (const raw of [alias, alias.toLowerCase(), id]) {
        expect(
          parseCodexQuery(new URLSearchParams({ hero: raw }).toString()).hero
        ).toBe(id);
      }
    }
    expect(parseCodexQuery('?hero=Common').hero).toBe('Common');
    expect(parseCodexQuery('?hero=UnknownHero').hero).toBe('all');
  });
});

describe('codex filtering', () => {
  const cards: Record<string, CardDefinition> = {
    'item-lighter': {
      title: '打火机',
      type: 'Item',
      size: 'Small',
      heroes: ['Vanessa'],
      tags: ['Tool'],
      startingTier: 'Bronze',
      attributes: { Bronze: { BurnApplyAmount: 4 } },
      lines: [],
      enchantments: {}
    },
    'skill-flame': {
      title: '烈焰之心',
      type: 'Skill',
      size: 'Medium',
      heroes: ['Common'],
      tags: [],
      startingTier: 'Diamond',
      attributes: {},
      lines: [],
      enchantments: {}
    }
  };
  const enNames: Record<string, string> = {
    'item-lighter': 'Lighter',
    'skill-flame': 'Flame Heart',
    'mon-pyro': 'Pyro',
    'mon-pyro-hidden': 'Pyro (Tutorial)',
    'trainer-adira': 'Adira',
    'pedestal-tomb': 'Yetarian Tomb'
  };
  const zhNames: Record<string, string> = {
    'item-lighter': '打火机',
    'skill-flame': '烈焰之心'
  };
  const encounters: Record<string, EncounterDefinition> = {
    'mon-pyro': {
      kind: 'monster',
      title: '火灵',
      tier: 'Bronze',
      codexVisible: true,
      monster: {
        monsterId: 'm1',
        level: 1,
        health: 100,
        gold: 2,
        xp: 3,
        board: [{ templateId: 'item-lighter', tier: 'Bronze', size: 1 }],
        skills: [{ templateId: 'skill-flame', tier: 'Bronze' }]
      }
    },
    'mon-pyro-hidden': {
      kind: 'monster',
      title: '火灵',
      internalName: 'Pyro Tutorial',
      tier: 'Bronze',
      codexVisible: false,
      monster: {
        monsterId: 'm1',
        level: 1,
        health: 100,
        gold: 2,
        xp: 3,
        board: []
      }
    },
    'trainer-adira': {
      kind: 'trainer',
      title: '阿迪拉',
      tier: 'Diamond',
      heroes: ['Common'],
      codexVisible: true,
      description: '传授钻石级技能'
    },
    'pedestal-tomb': {
      kind: 'pedestal',
      title: '耶塔里亚古墓',
      tier: 'Legendary',
      heroes: ['Common'],
      codexVisible: true,
      pedestal: { behavior: 'enchant', enchantment: 'Icy' }
    }
  };

  const englishName = (id: string) => enNames[id] ?? null;
  const chineseName = (id: string) => zhNames[id] ?? null;
  const indexedEncounters = indexCodexEncounters(
    encounters,
    chineseName,
    englishName
  );

  test('searches items by Chinese, English, and tag labels', () => {
    const indexed = indexCodexCards(
      cards,
      englishName,
      { Tool: '工具' },
      'Item'
    );
    const byEn = filterIndexedCards(indexed, {
      ...DEFAULT_CODEX_QUERY,
      tab: 'items',
      q: 'lighter'
    });
    expect(byEn.map((r) => r.id)).toEqual(['item-lighter']);

    const byTag = filterIndexedCards(indexed, {
      ...DEFAULT_CODEX_QUERY,
      tab: 'items',
      q: '工具',
      size: 'Small'
    });
    expect(byTag.map((r) => r.id)).toEqual(['item-lighter']);

    const withDebug = {
      ...cards,
      'item-debug': {
        ...cards['item-lighter'],
        title: '[DEBUG] Test Item'
      }
    };
    const indexedDebug = indexCodexCards(withDebug, englishName, {}, 'Item');
    expect(
      filterIndexedCards(indexedDebug, {
        ...DEFAULT_CODEX_QUERY,
        tab: 'items'
      }).map((r) => r.id)
    ).toEqual(['item-lighter']);
    expect(
      filterIndexedCards(indexedDebug, {
        ...DEFAULT_CODEX_QUERY,
        tab: 'items',
        showAll: true
      }).map((r) => r.id)
    ).toEqual(['item-debug', 'item-lighter']);
  });

  test('unspawnable cards without art stay searchable under show all', () => {
    const definitions = {
      ...cards,
      barrel: {
        ...cards['item-lighter'],
        title: 'Old Barrel',
        codexVisible: false
      }
    };
    const indexed = indexCodexCards(definitions, () => null, {}, 'Item');
    const ids = (showAll: boolean) =>
      filterIndexedCards(indexed, {
        ...DEFAULT_CODEX_QUERY,
        q: 'Barrel',
        showAll
      }).map((row) => row.id);
    expect(ids(false)).toEqual([]);
    expect(ids(true)).toEqual(['barrel']);
  });

  test('hides non-canonical variants by default and searches monsters by drop names', () => {
    const monsters = filterIndexedEncounters(indexedEncounters, {
      ...DEFAULT_CODEX_QUERY,
      tab: 'monsters'
    });
    expect(monsters.map((r) => r.id)).toEqual(['mon-pyro']);

    const byDrop = filterIndexedEncounters(indexedEncounters, {
      ...DEFAULT_CODEX_QUERY,
      tab: 'monsters',
      q: '打火机'
    });
    expect(byDrop.map((r) => r.id)).toEqual(['mon-pyro']);

    const withVariants = filterIndexedEncounters(indexedEncounters, {
      ...DEFAULT_CODEX_QUERY,
      tab: 'monsters',
      showAll: true
    });
    expect(withVariants.map((r) => r.id)).toEqual([
      'mon-pyro',
      'mon-pyro-hidden'
    ]);
  });

  test('filters events and pedestals by subKind', () => {
    const pedestals = filterIndexedEncounters(indexedEncounters, {
      ...DEFAULT_CODEX_QUERY,
      tab: 'events',
      subKind: 'pedestal'
    });
    expect(pedestals.map((r) => r.id)).toEqual(['pedestal-tomb']);
  });

  test('matches GameData Hero8 entries against canonical TheDragons filter', () => {
    const dragonCards: Record<string, CardDefinition> = {
      ...cards,
      'item-dragon': {
        title: '龙息',
        type: 'Item',
        size: 'Medium',
        heroes: ['Hero8'],
        tags: [],
        startingTier: 'Silver',
        attributes: {},
        lines: [],
        enchantments: {}
      }
    };
    const dragonEncounters: Record<string, EncounterDefinition> = {
      ...encounters,
      'merchant-dragon': {
        kind: 'merchant',
        title: '双龙商人',
        tier: 'Gold',
        heroes: ['Hero8'],
        codexVisible: true
      }
    };

    const items = indexCodexCards(dragonCards, englishName, {}, 'Item');
    const merchants = indexCodexEncounters(
      dragonEncounters,
      chineseName,
      englishName
    );
    expect(
      filterIndexedCards(items, {
        ...DEFAULT_CODEX_QUERY,
        tab: 'items',
        hero: 'TheDragons'
      }).map((r) => r.id)
    ).toEqual(['item-dragon']);

    expect(
      filterIndexedEncounters(merchants, {
        ...DEFAULT_CODEX_QUERY,
        tab: 'merchants',
        hero: 'TheDragons'
      }).map((r) => r.id)
    ).toEqual(['merchant-dragon']);
  });

  test('precomputes card search text once and filters repeatedly without re-indexing or cross-field matches', () => {
    const extendedCards: Record<string, CardDefinition> = {
      'item-b': {
        ...cards['item-lighter'],
        title: 'Beta Blade',
        startingTier: 'Bronze',
        tags: ['Weapon']
      },
      'item-a': {
        ...cards['item-lighter'],
        title: 'Alpha Shield',
        startingTier: 'Bronze',
        tags: ['Tool']
      },
      'item-c': {
        ...cards['item-lighter'],
        title: 'Crimson Flame Heart',
        startingTier: 'Gold',
        tags: ['Burn']
      }
    };
    const lookup = vi.fn((id: string) =>
      id === 'item-c' ? 'Flame Heart' : null
    );
    const indexed = indexCodexCards(
      extendedCards,
      lookup,
      { Weapon: '武器' },
      'Item'
    );
    expect(lookup).toHaveBeenCalledTimes(3);
    // Pre-sorted by tier then Intl.Collator title order.
    expect(indexed.map((row) => row.id)).toEqual([
      'item-a',
      'item-b',
      'item-c'
    ]);

    lookup.mockClear();
    expect(
      filterIndexedCards(indexed, {
        ...DEFAULT_CODEX_QUERY,
        tab: 'items',
        q: 'flame heart'
      }).map((row) => row.id)
    ).toEqual(['item-c']);
    // Field boundary prevents matching across title + tag concatenation.
    expect(
      filterIndexedCards(indexed, {
        ...DEFAULT_CODEX_QUERY,
        tab: 'items',
        q: 'blade weapon'
      })
    ).toEqual([]);
    expect(lookup).not.toHaveBeenCalled();
  });

  test('precomputes encounter search text once and preserves monster vs non-monster ordering', () => {
    const richEncounters: Record<string, EncounterDefinition> = {
      ...encounters,
      'mon-boss': {
        kind: 'monster',
        title: '炎魔',
        tier: 'Gold',
        codexVisible: true,
        monster: {
          monsterId: 'm2',
          level: 5,
          health: 500,
          gold: 10,
          xp: 5,
          board: []
        }
      },
      'mon-weak': {
        kind: 'monster',
        title: '小火灵',
        tier: 'Bronze',
        codexVisible: true,
        monster: {
          monsterId: 'm0',
          level: 1,
          health: 50,
          gold: 1,
          xp: 1,
          board: []
        }
      }
    };
    const nameLookup = vi.fn((id: string) => zhNames[id] ?? null);
    const enLookup = vi.fn((id: string) => enNames[id] ?? null);
    const indexed = indexCodexEncounters(richEncounters, nameLookup, enLookup);
    nameLookup.mockClear();
    enLookup.mockClear();

    expect(
      filterIndexedEncounters(indexed, {
        ...DEFAULT_CODEX_QUERY,
        tab: 'monsters'
      }).map((row) => row.id)
    ).toEqual(['mon-weak', 'mon-pyro', 'mon-boss']);
    expect(
      filterIndexedEncounters(indexed, {
        ...DEFAULT_CODEX_QUERY,
        tab: 'monsters',
        q: 'flame heart'
      }).map((row) => row.id)
    ).toEqual(['mon-pyro']);
    expect(nameLookup).not.toHaveBeenCalled();
    expect(enLookup).not.toHaveBeenCalled();
  });
});

function requestUrl(input: RequestInfo | URL): string {
  if (typeof input === 'string') return input;
  return input instanceof URL ? input.toString() : input.url;
}

async function flushMicrotasks(rounds = 8): Promise<void> {
  if (rounds === 0) return;
  await act(async () => {
    await Promise.resolve();
  });
  await flushMicrotasks(rounds - 1);
}

function setInputValue(input: HTMLInputElement, value: string) {
  const setter = Object.getOwnPropertyDescriptor(
    HTMLInputElement.prototype,
    'value'
  )?.set;
  setter?.call(input, value);
  input.dispatchEvent(new Event('input', { bubbles: true }));
}

describe('CodexPage search input responsiveness and URL sync', () => {
  let root: Root | null = null;
  let container: HTMLDivElement;

  const indexPayload = {
    version: catalogVersions.index,
    cards: {},
    names: {
      'item-flame': 'Flame Heart',
      'item-lighter': 'Lighter'
    },
    fx: {},
    heroes: {},
    encounterArt: {},
    encounterSteps: [],
    icons: {},
    cardChrome: {},
    text: { en: 'text-en-0123456789abcdef0123.json' },
    encounters: {}
  };

  const textPayload = {
    version: catalogVersions.text,
    cards: {
      'item-flame': {
        title: 'Flame Heart',
        type: 'Item',
        size: 'Small',
        heroes: ['Vanessa'],
        tags: ['Burn'],
        startingTier: 'Bronze',
        attributes: {},
        lines: [],
        enchantments: {}
      },
      'item-lighter': {
        title: 'Lighter',
        type: 'Item',
        size: 'Small',
        heroes: ['Vanessa'],
        tags: ['Tool'],
        startingTier: 'Bronze',
        attributes: {},
        lines: [],
        enchantments: {}
      }
    },
    enchantments: [],
    names: {},
    tagLabels: { Burn: 'Burn', Tool: 'Tool' },
    keywords: {}
  };

  beforeEach(() => {
    vi.useFakeTimers();
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = requestUrl(input);
        const body = url.endsWith('index.json') ? indexPayload : textPayload;
        return new Response(JSON.stringify(body), {
          status: 200,
          headers: { 'Content-Type': 'application/json' }
        });
      })
    );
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
    vi.useRealTimers();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  test('keeps trailing spaces while typing multi-word queries, debounces URL sync, and responds to external URL changes', async () => {
    window.history.replaceState({}, '', '/codex?lang=en');
    const spaLocation = createSpaLocation();
    const replacedSearches: string[] = [];

    const renderAtCurrentLocation = async () => {
      const loc = spaLocation.current();
      await act(async () => {
        root!.render(
          createElement(CodexPage, {
            location: loc,
            onReplaceSearch: (nextSearch: string) => {
              replacedSearches.push(nextSearch);
              spaLocation.replaceSearch(nextSearch);
              root!.render(
                createElement(CodexPage, {
                  location: spaLocation.current(),
                  onReplaceSearch: (nested: string) => {
                    replacedSearches.push(nested);
                    spaLocation.replaceSearch(nested);
                  }
                })
              );
            }
          })
        );
      });
    };

    root = createRoot(container);
    await renderAtCurrentLocation();
    await flushMicrotasks();

    const input = container.querySelector<HTMLInputElement>(
      'input[type="search"]'
    );
    expect(input).not.toBeNull();

    // Typing a word with a trailing space must NOT drop the space immediately or after URL sync.
    await act(async () => {
      setInputValue(input!, 'Flame ');
    });
    expect(input!.value).toBe('Flame ');
    // URL update is debounced, so not written synchronously on keystroke.
    expect(replacedSearches).toEqual([]);

    await act(async () => {
      vi.advanceTimersByTime(CODEX_SEARCH_SYNC_MS);
    });
    expect(replacedSearches).toEqual(['?lang=en&q=Flame']);
    expect(window.location.search).toBe('?lang=en&q=Flame');
    // Trailing space stays intact in local input state even after trimmed URL sync echoes back!
    expect(input!.value).toBe('Flame ');

    // Continue typing the second word.
    await act(async () => {
      setInputValue(input!, 'Flame Heart');
    });
    expect(input!.value).toBe('Flame Heart');
    await act(async () => {
      vi.advanceTimersByTime(CODEX_SEARCH_SYNC_MS);
    });
    expect(window.location.search).toBe('?lang=en&q=Flame+Heart');
    expect(container.textContent).toContain('Flame Heart');
    expect(container.textContent).not.toContain('Lighter');

    // External URL navigation (e.g. browser back/forward) syncs back into local input state.
    window.history.replaceState({}, '', '/codex?lang=en&q=Lighter');
    await renderAtCurrentLocation();
    await flushMicrotasks();
    expect(input!.value).toBe('Lighter');
    expect(container.textContent).toContain('Lighter');
  });

  test('builds card search indexes once and does not rebuild on subsequent keystrokes', async () => {
    window.history.replaceState({}, '', '/codex?lang=en');
    const spaLocation = createSpaLocation();
    const indexSpy = vi.mocked(indexCodexCards);
    indexSpy.mockClear();

    const mountOrUpdate = async () => {
      const loc = spaLocation.current();
      await act(async () => {
        root!.render(
          createElement(CodexPage, {
            location: loc,
            onReplaceSearch: (nextSearch: string) => {
              spaLocation.replaceSearch(nextSearch);
              root!.render(
                createElement(CodexPage, {
                  location: spaLocation.current(),
                  onReplaceSearch: (nested: string) => {
                    spaLocation.replaceSearch(nested);
                  }
                })
              );
            }
          })
        );
      });
    };

    root = createRoot(container);
    await mountOrUpdate();
    await flushMicrotasks();

    // Catalog has loaded and built the Item/Skill indexes.
    const itemCallsAfterLoad = indexSpy.mock.calls.filter(
      ([cardsArg, , , type]) => cardsArg !== undefined && type === 'Item'
    ).length;
    const skillCallsAfterLoad = indexSpy.mock.calls.filter(
      ([cardsArg, , , type]) => cardsArg !== undefined && type === 'Skill'
    ).length;
    expect(itemCallsAfterLoad).toBe(1);
    expect(skillCallsAfterLoad).toBe(1);

    const input = container.querySelector<HTMLInputElement>(
      'input[type="search"]'
    );
    expect(input).not.toBeNull();

    // Clear spy and simulate typing multiple keystrokes + debounced URL sync.
    indexSpy.mockClear();
    await act(async () => {
      setInputValue(input!, 'F');
    });
    await act(async () => {
      setInputValue(input!, 'Fl');
    });
    await act(async () => {
      setInputValue(input!, 'Flame ');
    });
    await act(async () => {
      setInputValue(input!, 'Flame Heart');
    });
    await act(async () => {
      vi.advanceTimersByTime(CODEX_SEARCH_SYNC_MS);
    });
    await flushMicrotasks();

    expect(container.textContent).toContain('Flame Heart');
    expect(indexSpy).not.toHaveBeenCalled();
  });

  test('cancels pending search debounce and resets input on external navigation even when q is unchanged', async () => {
    window.history.replaceState({}, '', '/codex?lang=en&tab=skills');
    const spaLocation = createSpaLocation();
    const replacedSearches: string[] = [];

    const renderAtCurrentLocation = async () => {
      const loc = spaLocation.current();
      await act(async () => {
        root!.render(
          createElement(CodexPage, {
            location: loc,
            onReplaceSearch: (nextSearch: string) => {
              replacedSearches.push(nextSearch);
              spaLocation.replaceSearch(nextSearch);
            }
          })
        );
      });
    };

    root = createRoot(container);
    await renderAtCurrentLocation();
    await flushMicrotasks();

    const input = container.querySelector<HTMLInputElement>(
      'input[type="search"]'
    );
    expect(input).not.toBeNull();

    // Start typing while on ?lang=en&tab=skills (q=''), leaving the 180ms debounce pending.
    await act(async () => {
      setInputValue(input!, 'Flame');
    });
    expect(input!.value).toBe('Flame');

    // Navigate externally back to /codex?lang=en (still q='') BEFORE 180ms elapses.
    window.history.replaceState({}, '', '/codex?lang=en');
    await renderAtCurrentLocation();
    await flushMicrotasks();

    // Local input must immediately reset to the target URL's empty query.
    expect(input!.value).toBe('');

    // Advancing past the debounce window must NOT overwrite /codex?lang=en with ?q=Flame.
    await act(async () => {
      vi.advanceTimersByTime(CODEX_SEARCH_SYNC_MS * 2);
    });
    expect(replacedSearches).toEqual([]);
    expect(window.location.search).toBe('?lang=en');
    expect(input!.value).toBe('');
  });
});

describe('index.html preloads', () => {
  test('does not preload removed /bpp-mark.svg asset', () => {
    const indexHtmlPath = path.resolve(
      path.dirname(fileURLToPath(import.meta.url)),
      '..',
      'index.html'
    );
    const html = fs.readFileSync(indexHtmlPath, 'utf8');
    expect(html).not.toContain('/bpp-mark.svg');
  });
});
