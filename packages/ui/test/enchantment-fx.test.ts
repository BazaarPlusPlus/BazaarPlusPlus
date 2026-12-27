// @vitest-environment jsdom

import { afterEach, describe, expect, it, vi } from 'vite-plus/test';
import type { CardFx, Enchantment, FxMaterial } from '../src/game/index';
import { fragment } from '../src/game/enchantment-fx/program';

function material(
  enchant: Enchantment,
  keyword: string,
  size: FxMaterial['size'] = 'small'
): FxMaterial {
  const normal = [
    '_CRDSIZE_' + size.toUpperCase(),
    '_DEBUG_OFF',
    '_ENCHANTMENTSTATUS_' + keyword
  ];
  return {
    version: 1,
    profile: 'premium-card-v1',
    size,
    values: {},
    textures: {},
    keywords: { [enchant]: { normal, tiny: [...normal, '_ISTINY_ON'] } }
  };
}

describe('PremiumCard program selection', () => {
  it.each([
    ['Deadly', 'DANGEROUS'],
    ['Ethereal', 'SHINY'],
    ['Fiery', 'FIERY'],
    ['Golden', 'GOLDEN'],
    ['Heavy', 'HEAVY'],
    ['Icy', 'ICY'],
    ['Mossy', 'MOSSY'],
    ['Mystical', 'MYSTICAL'],
    ['Obsidian', 'OBSIDIAN'],
    ['Radiant', 'PRISMATIC'],
    ['Restorative', 'RESTORATIVE'],
    ['Shielded', 'TEMPERED'],
    ['Shiny', 'DAZZLING'],
    ['Toxic', 'TOXIC'],
    ['Turbo', 'TURBO']
  ] as const)('renders %s across card sizes', async (enchant, keyword) => {
    const sources = await Promise.all(
      (['small', 'medium', 'large'] as const).map((size) =>
        fragment(material(enchant, keyword, size), enchant, false)
      )
    );
    for (const source of sources) {
      expect(source).toContain('vec3 effect()');
      expect(source).not.toContain('__');
    }
  });

  it('allows Tiny only on Medium and Large cards in tiny mode', async () => {
    expect(
      await fragment(material('Tiny', 'TINY', 'small'), 'Tiny', true)
    ).toBeNull();
    expect(
      await fragment(material('Tiny', 'TINY', 'small'), 'Tiny', false)
    ).toBeNull();
    expect(
      await fragment(material('Tiny', 'TINY', 'medium'), 'Tiny', false)
    ).toBeNull();
    expect(
      await fragment(material('Tiny', 'TINY', 'large'), 'Tiny', false)
    ).toBeNull();
    expect(
      await fragment(material('Tiny', 'TINY', 'medium'), 'Tiny', true)
    ).toContain('_TinyBlocks');
    expect(
      await fragment(material('Tiny', 'TINY', 'large'), 'Tiny', true)
    ).toContain('_TinyBlocks');
  });

  it('checks the material revision and rejects tiny mode on non-Tiny enchantments', async () => {
    const atlas = material('Shiny', 'DAZZLING', 'medium');
    expect(await fragment(atlas, 'Shiny', false)).toContain(
      '_DazzlingGlintMap'
    );
    expect(await fragment(atlas, 'Shiny', true)).toBeNull();
    expect(await fragment({ ...atlas, version: 2 }, 'Shiny', false)).toBeNull();
  });

  it('clamps linear output before sRGB conversion for every shader', async () => {
    const source = await fragment(material('Fiery', 'FIERY'), 'Fiery', false);
    expect(source).not.toContain('vec3 acesToneMap');
    expect(source).toContain('linearToSrgb(clamp(effect(), 0.0, 1.0))');
    expect(source).toContain('uniform float _MainTex_MipBias');
    expect(source).toContain('texture(_MainTex, uv, _MainTex_MipBias)');
    expect(source).not.toContain('vec3 rgb = clamp(effect()');
  });

  it('binds Radiant UV speed as the exported vector and uses its xy motion', async () => {
    const source = await fragment(
      material('Radiant', 'PRISMATIC'),
      'Radiant',
      false
    );
    expect(source).toContain('uniform vec4 _PrismaticUVSpeed');
    expect(source).toContain('_PrismaticUVSpeed.xy');
  });

  it('uses native fire and Tiny material controls', async () => {
    const fiery = await fragment(material('Fiery', 'FIERY'), 'Fiery', false);
    const tiny = await fragment(
      material('Tiny', 'TINY', 'medium'),
      'Tiny',
      true
    );
    expect(fiery).toContain('_FireFlowSpeed');
    expect(fiery).toContain('_FireFlowDirectionRotation');
    expect(fiery).not.toContain('uniform float _FlowSpeed');
    expect(tiny).toContain('_TinyIcyShardScale');
    expect(tiny).toContain('_TinyParticleScale');
    expect(tiny).toContain(' / shardScale;');
  });

  it('keeps Icy overlay and shard coordinates aligned with Unity PremiumCard', async () => {
    const source = await fragment(material('Icy', 'ICY'), 'Icy', false);
    expect(source).toContain('seconds * 0.004');
    expect(source).toContain('1.16492605, 1.704059, 1.91445196');
    expect(source).toContain('_IceCrystalsScale + 0.35');
    expect(source).toContain('absorptionWeight * frost.a');
    expect(source).toContain(
      'mask * vec3(0.286556602, 0.650158703, 0.75) * backdrop'
    );
    expect(source).toContain('rotateUV(cardUV(uv) - 0.5, angle)');
    expect(source).toContain('(cardUV(uv) + seed - 0.5)');
    expect(source).toContain('shards.a);');
  });
});

function createMockWebGL2() {
  const deletedTextures: object[] = [];
  const gl = {
    VERTEX_SHADER: 1,
    FRAGMENT_SHADER: 2,
    COMPILE_STATUS: 3,
    LINK_STATUS: 4,
    ACTIVE_UNIFORMS: 5,
    SAMPLER_2D: 6,
    FLOAT_VEC2: 7,
    FLOAT_VEC3: 8,
    FLOAT_VEC4: 9,
    TEXTURE_2D: 10,
    RGBA: 11,
    RGBA8: 12,
    SRGB8_ALPHA8: 13,
    UNSIGNED_BYTE: 14,
    LINEAR: 15,
    NEAREST: 16,
    REPEAT: 17,
    CLAMP_TO_EDGE: 18,
    MIRRORED_REPEAT: 19,
    TEXTURE_WRAP_S: 20,
    TEXTURE_WRAP_T: 21,
    TEXTURE_MAG_FILTER: 22,
    TEXTURE_MIN_FILTER: 23,
    TEXTURE_MAX_LEVEL: 24,
    TEXTURE0: 25,
    TRIANGLES: 26,
    createShader: () => ({}),
    shaderSource: () => undefined,
    compileShader: () => undefined,
    getShaderParameter: () => true,
    deleteShader: () => undefined,
    createProgram: () => ({}),
    attachShader: () => undefined,
    linkProgram: vi.fn(),
    getProgramParameter: (_program: unknown, pname: number) =>
      pname === 5 ? 2 : true,
    deleteProgram: vi.fn(),
    getActiveUniform: (_program: unknown, index: number) =>
      index === 0
        ? { type: 6, name: '_MainTex' }
        : { type: 100, name: 'seconds' },
    getUniformLocation: () => ({}),
    createTexture: () => ({}),
    deleteTexture: (texture: object | null) => {
      if (texture) deletedTextures.push(texture);
    },
    bindTexture: () => undefined,
    texImage2D: vi.fn(),
    texParameteri: () => undefined,
    generateMipmap: () => undefined,
    isContextLost: () => false,
    viewport: () => undefined,
    useProgram: () => undefined,
    activeTexture: () => undefined,
    uniform1i: () => undefined,
    uniform1f: () => undefined,
    uniform2fv: () => undefined,
    uniform3fv: () => undefined,
    uniform4fv: () => undefined,
    drawArrays: () => undefined
  };
  return { gl, deletedTextures };
}

function makeFace(file: string, w: number, h: number) {
  const canvas = document.createElement('canvas');
  Object.defineProperty(canvas, 'clientWidth', {
    configurable: true,
    value: w
  });
  Object.defineProperty(canvas, 'clientHeight', {
    configurable: true,
    value: h
  });
  const mat: FxMaterial = {
    ...material('Fiery', 'FIERY', 'small'),
    textures: {
      _MainTex: {
        file,
        size: [256, 512],
        colorSpace: 1,
        wrap: [1, 1],
        filter: 1,
        mipCount: 1,
        st: [1, 1, 0, 0]
      }
    }
  };
  const source: CardFx = {
    material: async () => mat,
    texture: async () => new Blob()
  };
  return { canvas, source };
}

async function setupRendererMocks() {
  vi.resetModules();
  const { gl, deletedTextures } = createMockWebGL2();
  const intersectionCallbacks: IntersectionObserverCallback[] = [];
  const resizeCallbacks: ResizeObserverCallback[] = [];
  const rafQueue = new Map<number, FrameRequestCallback>();
  let nextFrame = 0;
  const painted: HTMLCanvasElement[] = [];

  class MockIntersectionObserver {
    constructor(cb: IntersectionObserverCallback) {
      intersectionCallbacks.push(cb);
    }
    observe() {}
    unobserve() {}
    disconnect() {}
  }

  class MockResizeObserver {
    constructor(cb: ResizeObserverCallback) {
      resizeCallbacks.push(cb);
    }
    observe() {}
    unobserve() {}
    disconnect() {}
  }

  vi.stubGlobal('IntersectionObserver', MockIntersectionObserver);
  vi.stubGlobal('ResizeObserver', MockResizeObserver);
  const motion = Object.assign(new EventTarget(), { matches: false });
  vi.stubGlobal('matchMedia', () => motion);
  vi.stubGlobal('createImageBitmap', async () => ({
    close: () => undefined
  }));
  vi.stubGlobal('requestAnimationFrame', (cb: FrameRequestCallback) => {
    rafQueue.set(++nextFrame, cb);
    return nextFrame;
  });
  vi.stubGlobal('cancelAnimationFrame', (id: number) => rafQueue.delete(id));
  vi.stubGlobal('devicePixelRatio', 2);

  const getContext = vi
    .spyOn(HTMLCanvasElement.prototype, 'getContext')
    .mockImplementation(function (this: HTMLCanvasElement, contextId: string) {
      if (contextId === 'webgl2')
        return gl as unknown as WebGL2RenderingContext;
      if (contextId === '2d')
        return {
          drawImage: () => painted.push(this)
        } as unknown as CanvasRenderingContext2D;
      return null;
    });

  const flushRaf = (ts = 100) => {
    const next = [...rafQueue.values()];
    rafQueue.clear();
    for (const cb of next) cb(ts);
    return painted.splice(0);
  };

  const { observeFx } = await import('../src/game/enchantment-fx/renderer');

  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'performance'] });
  function mount(file: string, still = false, fixedTime?: number) {
    const { canvas, source } = makeFace(file, 100, 200);
    const stop = observeFx(canvas, source, 'Fiery', still, fixedTime)!;
    intersectionCallbacks[0](
      [
        {
          target: canvas,
          isIntersecting: true
        } as unknown as IntersectionObserverEntry
      ],
      {} as IntersectionObserver
    );
    return { canvas, stop };
  }

  return {
    observeFx,
    mount,
    motion,
    rafQueue,
    gl,
    get buffer() {
      return getContext.mock.contexts[0] as HTMLCanvasElement;
    },
    deletedTextures,
    intersectionCallbacks,
    resizeCallbacks,
    flushRaf
  };
}

describe('Renderer regressions', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
    vi.resetModules();
  });

  it('releases the buffer immediately and reuses GPU resources on a quick remount', async () => {
    const renderer = await setupRendererMocks();
    const { mount, gl, flushRaf, deletedTextures } = renderer;
    const first = mount('shared.webp', true);
    const { buffer } = renderer;
    expect([buffer.width, buffer.height]).toEqual([0, 0]);
    await vi.dynamicImportSettled();
    expect(flushRaf()).toEqual([first.canvas]);
    expect([buffer.width, buffer.height]).toEqual([200, 400]);
    first.stop();
    expect([buffer.width, buffer.height]).toEqual([0, 0]);

    await vi.advanceTimersByTimeAsync(14_999);
    const second = mount('shared.webp', true);
    await vi.dynamicImportSettled();
    expect(flushRaf()).toEqual([second.canvas]);
    await vi.advanceTimersByTimeAsync(15_000);
    expect(gl.linkProgram).toHaveBeenCalledTimes(1);
    expect(gl.texImage2D).toHaveBeenCalledTimes(1);
    expect(gl.deleteProgram).not.toHaveBeenCalled();
    expect(deletedTextures).toHaveLength(0);
    second.stop();
  });

  it('evicts programs and textures after 15 seconds without cards', async () => {
    const { mount, gl, flushRaf, deletedTextures } = await setupRendererMocks();
    const first = mount('expired.webp');
    await vi.dynamicImportSettled();
    flushRaf();
    first.stop();
    await vi.advanceTimersByTimeAsync(14_999);
    expect(gl.deleteProgram).not.toHaveBeenCalled();
    expect(deletedTextures).toHaveLength(0);
    await vi.advanceTimersByTimeAsync(1);
    expect(gl.deleteProgram).toHaveBeenCalledTimes(1);
    expect(deletedTextures).toHaveLength(1);

    const second = mount('expired.webp');
    await vi.dynamicImportSettled();
    expect(flushRaf()).toEqual([second.canvas]);
    expect(gl.linkProgram).toHaveBeenCalledTimes(2);
    expect(gl.texImage2D).toHaveBeenCalledTimes(2);
    second.stop();
  });

  it('cancels idle teardown on context loss before restoring resources', async () => {
    const renderer = await setupRendererMocks();
    const first = renderer.mount('restored.webp');
    await vi.dynamicImportSettled();
    renderer.flushRaf();
    first.stop();
    renderer.buffer.dispatchEvent(new Event('webglcontextlost'));
    expect(vi.getTimerCount()).toBe(0);
    renderer.buffer.dispatchEvent(new Event('webglcontextrestored'));
    const second = renderer.mount('restored.webp');
    await vi.dynamicImportSettled();
    expect(renderer.flushRaf()).toEqual([second.canvas]);
    expect(renderer.gl.linkProgram).toHaveBeenCalledTimes(2);
    expect(renderer.gl.texImage2D).toHaveBeenCalledTimes(2);
    second.stop();
  });

  it('paints staggered mounts and resizes immediately without shifting animation ticks', async () => {
    const { mount, flushRaf, resizeCallbacks } = await setupRendererMocks();
    const first = mount('a.webp');
    await vi.dynamicImportSettled();
    expect(flushRaf(0)).toEqual([first.canvas]);
    const second = mount('b.webp');
    await vi.dynamicImportSettled();
    expect(flushRaf(16)).toEqual([second.canvas]);
    const both = [first.canvas, second.canvas];
    expect(flushRaf(32)).toEqual(both);
    expect(flushRaf(48)).toEqual([]);
    expect(flushRaf(64)).toEqual(both);
    resizeCallbacks[0](
      [{ target: first.canvas } as unknown as ResizeObserverEntry],
      {} as ResizeObserver
    );
    expect(flushRaf(80)).toEqual([first.canvas]);
    expect(flushRaf(96)).toEqual(both);
    first.stop();
    second.stop();
  });

  it('honors fixed time and stops scheduling after the reduced-motion repaint', async () => {
    const { mount, motion, flushRaf, rafQueue, gl } =
      await setupRendererMocks();
    const seconds = vi.spyOn(gl, 'uniform1f');
    const animated = mount('motion.webp');
    await vi.dynamicImportSettled();
    flushRaf(0);
    const fixed = mount('fixed.webp', false, 0);
    await vi.dynamicImportSettled();
    expect(flushRaf(8)).toEqual([fixed.canvas]);
    expect(seconds).toHaveBeenLastCalledWith(expect.anything(), 0);
    motion.matches = true;
    motion.dispatchEvent(new Event('change'));
    expect(flushRaf(16)).toHaveLength(2);
    expect(rafQueue.size).toBe(0);
    motion.matches = false;
    motion.dispatchEvent(new Event('change'));
    expect(flushRaf(24)).toHaveLength(2);
    expect(flushRaf(32)).toEqual([animated.canvas]);
    animated.stop();
    expect(rafQueue.size).toBe(0);
    fixed.stop();
  });

  it('resumes a sweep after hitting the 6 ms time budget', async () => {
    const { mount, flushRaf, gl } = await setupRendererMocks();
    vi.spyOn(gl, 'drawArrays').mockImplementation(() => {
      vi.advanceTimersByTime(6);
    });
    const first = mount('budget.webp');
    const second = mount('budget.webp');
    await vi.dynamicImportSettled();
    expect(flushRaf(0)).toEqual([first.canvas]);
    expect(flushRaf(16)).toEqual([second.canvas]);
    expect(flushRaf(32)).toEqual([]);
    expect(flushRaf(48)).toEqual([first.canvas]);
    expect(flushRaf(64)).toEqual([second.canvas]);
    first.stop();
    second.stop();
  });

  it('finishes each budgeted sweep before starting the next 32 ms interval', async () => {
    const { mount, flushRaf } = await setupRendererMocks();
    const cards = Array.from({ length: 25 }, () => mount('many.webp'));
    await vi.dynamicImportSettled();
    for (const start of [0, 64]) {
      const frames = [start, start + 16, start + 32].map(flushRaf);
      expect(frames.map((frame) => frame.length)).toEqual([12, 12, 1]);
      const drawn = new Set(frames.flat());
      for (const card of cards) expect(drawn.has(card.canvas)).toBe(true);
      expect(flushRaf(start + 48)).toEqual([]);
    }
    for (const card of cards) card.stop();
  });

  it('keeps canvas backing dimensions aligned to integer client size when ResizeObserver reports fractional contentRect', async () => {
    const { observeFx, intersectionCallbacks, resizeCallbacks, flushRaf } =
      await setupRendererMocks();
    const { canvas, source } = makeFace('fractional.webp', 100, 169);
    const stop = observeFx(canvas, source, 'Fiery', true);

    try {
      for (const cb of resizeCallbacks) {
        cb(
          [
            {
              target: canvas,
              contentRect: { width: 100.333, height: 169.333 }
            } as unknown as ResizeObserverEntry
          ],
          {} as ResizeObserver
        );
      }
      for (const cb of intersectionCallbacks) {
        cb(
          [
            {
              target: canvas,
              isIntersecting: true
            } as unknown as IntersectionObserverEntry
          ],
          {} as IntersectionObserver
        );
      }
      await vi.dynamicImportSettled();
      flushRaf(100);

      expect(canvas.width / canvas.clientWidth).toBe(2);
      expect(canvas.height / canvas.clientHeight).toBe(2);
    } finally {
      stop?.();
    }
  });

  it('does not self-evict active textures when more than 32 unique textures are mounted simultaneously', async () => {
    const { observeFx, deletedTextures, intersectionCallbacks, flushRaf } =
      await setupRendererMocks();
    const stops: Array<(() => void) | undefined> = [];
    const canvases: HTMLCanvasElement[] = [];

    try {
      for (let i = 0; i < 36; i++) {
        const { canvas, source } = makeFace(`card-${i}.webp`, 100, 200);
        canvases.push(canvas);
        stops.push(observeFx(canvas, source, 'Fiery', true));
      }
      for (const cb of intersectionCallbacks) {
        cb(
          canvases.map(
            (target) =>
              ({
                target,
                isIntersecting: true
              }) as unknown as IntersectionObserverEntry
          ),
          {} as IntersectionObserver
        );
      }
      await vi.dynamicImportSettled();
      for (let tick = 1; tick <= 5; tick++) flushRaf(tick * 100);

      expect(deletedTextures).toHaveLength(0);
      for (const canvas of canvases) {
        expect(canvas.width).toBeGreaterThan(0);
      }
    } finally {
      for (const stop of stops) stop?.();
    }
  });
});
