import { describe, expect, it } from 'vite-plus/test';
import { catalogUrl } from '../src/catalog';
import { loadEncounters, loadText } from '../src/game/catalog-store';

const malformedTextFetcher = async () =>
  Response.json({
    version: 2,
    enchantments: [{}],
    cards: { sword: { enchantments: { Shiny: '0' } } }
  });

const malformedEncounterFetcher = async () =>
  Response.json({ version: 1, encounters: { boss: null } });

const validSocketTextFetcher = async () =>
  Response.json({
    version: 2,
    enchantments: [],
    cards: {},
    socketEffects: {
      socket: {
        title: 'D Note (Shield)',
        lines: [],
        enchantments: {}
      }
    }
  });

describe('catalog contract boundaries', () => {
  it('joins catalog bases with or without a trailing slash', () => {
    expect(catalogUrl('/catalog', 'index.json')).toBe('/catalog/index.json');
    expect(catalogUrl('/catalog/', '/index.json')).toBe('/catalog/index.json');
  });

  it('rejects malformed nested Card Text entries', async () => {
    await expect(loadText(malformedTextFetcher, '/text.json')).rejects.toThrow(
      'Invalid Card Text'
    );
  });

  it('accepts the optional socketEffects map and rejects malformed values', async () => {
    const loaded = await loadText(validSocketTextFetcher, '/text.json');
    expect(loaded.socketEffects.socket.title).toBe('D Note (Shield)');
    await expect(
      loadText(
        async () =>
          Response.json({
            version: 2,
            enchantments: [],
            cards: {},
            socketEffects: []
          }),
        '/text.json'
      )
    ).rejects.toThrow('Invalid Card Text');
  });

  it('rejects malformed nested Encounter Catalog entries', async () => {
    await expect(
      loadEncounters(malformedEncounterFetcher, '/encounters.json')
    ).rejects.toThrow('Invalid Encounter Catalog');
  });
});
