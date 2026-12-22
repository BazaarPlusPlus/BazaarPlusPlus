import { describe, expect, it } from 'vite-plus/test';
import { catalogUrl, readSocketFx } from '../src/catalog';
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

  it('rejects malformed Socket FX texture filenames, filter ranges and geometry', () => {
    const tex = {
      file: 'tex-0123456789abcdef0123.webp',
      size: [64, 64],
      wrap: [0, 0],
      filter: 1,
      mipCount: 4,
      colorSpace: 1,
      st: [1, 1, 0, 0]
    };
    const colors = {
      _Color: [1, 1, 1, 1],
      _OverlayColor1: [1, 1, 1, 1],
      _OverlayColor2: [1, 1, 1, 1],
      _EdgeColor: [0, 0, 0, 0],
      _BaseRemapRGBA: [1, 0, 0, 0],
      _Overlay1RemapRGBA: [1, 0, 0, 0],
      _Overlay2RemapRGBA: [1, 0, 0, 0],
      _Layer2ChannelMask: [1, 1, 1, 1]
    };
    const values = {
      _UPan: 0,
      _VPan: 0,
      _UScale: 0,
      _VScale: 0,
      _Overlay1UPan: 0,
      _Overlay1VPan: 0,
      _Overlay1UScale: 0,
      _Overlay1VScale: 0,
      _Overlay1UOffset: 0,
      _Overlay1VOffset: 0,
      _Layer2Cutoff: 0.4,
      _Layer2Feather: 0.4,
      _EdgeMaskUSize: 0.2,
      _EdgeMaskVSize: 0.2,
      _DistortionUPan: 0,
      _DistortionVPan: 0,
      _DistortionRotatorSpeed: 0,
      _DistortionInitialRotation: 0,
      _LocalVFXAlpha: 1
    };
    const size = {
      frameSize: [3.8, 3.5],
      particles: {
        rate: 5,
        lifetime: [2, 2.8],
        size: [1, 2],
        shapeScale: [1, 1],
        tiles: [3, 3],
        startColor: [1, 1, 1, 1],
        colorGradient: { colors: [[0, 1, 1, 1]], alphas: [[0, 1]] },
        sizeCurve: [[0, 1]],
        pivot: [0, 0.5]
      }
    };
    const make = () => ({
      version: 1,
      profile: 'layered-master-socket-v1',
      attribute: 'heated',
      frame: {
        blend: [1, 10],
        sortOrder: 0,
        keywords: [
          '_OVERLAY1_ON',
          '_OVERLAY2_ON',
          '_OVERLAY2BLENDMODE_ERODECHANNELONLY'
        ],
        colors,
        values,
        textures: {
          _MainTex: { ...tex },
          _OverlayTexture1: { ...tex },
          _OverlayTexture2: { ...tex }
        }
      },
      glow: {
        blend: [1, 10],
        sortOrder: 15,
        keywords: ['_OVERLAY1_ON'],
        colors,
        values,
        textures: { _MainTex: { ...tex }, _OverlayTexture1: { ...tex } }
      },
      particles: {
        blend: [5, 10],
        sortOrder: 5,
        keywords: ['_BASEDISTORTION_ON'],
        colors,
        values,
        textures: { _MainTex: { ...tex }, _DistortionTexture: { ...tex } }
      },
      sizes: {
        S: structuredClone(size),
        M: structuredClone(size),
        L: structuredClone(size)
      }
    });
    expect(readSocketFx(make(), 'heated').attribute).toBe('heated');

    const arrayFile = make();
    (
      arrayFile.frame.textures['_MainTex'] as unknown as { file: unknown }
    ).file = [tex.file];
    expect(() => readSocketFx(arrayFile, 'heated')).toThrow(
      'Invalid Socket FX'
    );

    const badFilter = make();
    badFilter.glow.textures['_MainTex'].filter = 5;
    expect(() => readSocketFx(badFilter, 'heated')).toThrow(
      'Invalid Socket FX'
    );

    const badColorSpace = make();
    badColorSpace.particles.textures['_MainTex'].colorSpace = 2;
    expect(() => readSocketFx(badColorSpace, 'heated')).toThrow(
      'Invalid Socket FX'
    );

    const badLifetime = make();
    badLifetime.sizes.S.particles.lifetime = [3, 2];
    expect(() => readSocketFx(badLifetime, 'heated')).toThrow(
      'Invalid Socket FX'
    );

    const nullMipBias = make();
    (
      nullMipBias.frame.textures['_MainTex'] as unknown as { mipBias: unknown }
    ).mipBias = null;
    expect(() => readSocketFx(nullMipBias, 'heated')).toThrow(
      'Invalid Socket FX'
    );

    const extraSize = make();
    (extraSize.sizes as Record<string, unknown>).XL = structuredClone(size);
    expect(() => readSocketFx(extraSize, 'heated')).toThrow(
      'Invalid Socket FX'
    );
  });
});
