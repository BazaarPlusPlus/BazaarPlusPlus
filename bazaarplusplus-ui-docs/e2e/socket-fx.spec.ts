import type { Locator, Page } from '@playwright/test';
import { expect, test } from './card-art';
import catalog from './fixtures/card-art/index.json' with { type: 'json' };
import type { SocketFxDescriptor } from '@bazaarplusplus/ui/game';

test.use({ deviceScaleFactor: 2, reducedMotion: 'reduce' });

async function installSocketFixtures(page: Page) {
  const file = 'tex-00000000000000000000.webp';
  const texture = {
    file,
    size: [64, 64],
    sourceSize: [64, 64],
    wrap: [1, 1],
    filter: 1,
    mipCount: 1,
    mipBias: 0,
    aniso: 1,
    colorSpace: 0,
    st: [1, 1, 0, 0]
  };
  const geometry = {
    frameSize: [3.8, 3.5] as [number, number],
    particles: {
      rate: 5,
      lifetime: [2, 2.8] as [number, number],
      size: [1, 2] as [number, number],
      shapeScale: [1, 1] as [number, number],
      tiles: [1, 1] as [number, number],
      startColor: [1, 1, 1, 0],
      colorGradient: {
        colors: [
          [0, 1, 1, 1],
          [1, 1, 1, 1]
        ],
        alphas: [
          [0, 0],
          [1, 0]
        ]
      },
      sizeCurve: [
        [0, 0],
        [1, 1]
      ],
      pivot: [0, 0] as [number, number]
    }
  };
  const baseValues = {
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
    _Layer2Cutoff: 0.2,
    _Layer2Feather: 0.1,
    _EdgeMaskUSize: 0.2,
    _EdgeMaskVSize: 0.2,
    _DistortionUPan: 0,
    _DistortionVPan: 0,
    _DistortionRotatorSpeed: 0,
    _DistortionInitialRotation: 0,
    _LocalVFXAlpha: 1
  };
  const socketFx = {
    heated: 'fx-aaaaaaaaaaaaaaaaaaaa.json',
    chilled: 'fx-bbbbbbbbbbbbbbbbbbbb.json'
  };
  const headers = { 'Access-Control-Allow-Origin': '*' };
  const mask = await page.evaluate(() => {
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = 64;
    const ctx = canvas.getContext('2d')!;
    ctx.fillStyle = 'white';
    ctx.fillRect(0, 0, 64, 64);
    ctx.clearRect(10, 10, 44, 44);
    return canvas.toDataURL('image/webp').split(',')[1];
  });
  let textures = 0;
  await page.route('**/card-art/index.json', (route) =>
    route.fulfill({ json: { ...catalog, socketFx }, headers })
  );
  await page.route('**/' + file, (route) => {
    textures++;
    return route.fulfill({
      body: Buffer.from(mask, 'base64'),
      contentType: 'image/webp',
      headers
    });
  });
  const descriptors: string[] = [];
  await Promise.all(
    (['heated', 'chilled'] as const).map((attribute) => {
      const tint = attribute === 'heated' ? [1, 0, 0, 1] : [0, 0, 1, 1];
      const colors = {
        _Color: tint,
        _OverlayColor1: [0, 0, 0, 0],
        _OverlayColor2: [1, 1, 1, 1],
        _EdgeColor: [0, 0, 0, 0],
        _BaseRemapRGBA: [1, 0, 0, 0],
        _Overlay1RemapRGBA: [1, 0, 0, 0],
        _Overlay2RemapRGBA: [1, 0, 0, 0],
        _Layer2ChannelMask: [1, 1, 1, 1]
      };
      const fx: SocketFxDescriptor = {
        version: 1,
        profile: 'layered-master-socket-v1',
        attribute,
        frame: {
          blend: [1, 10],
          sortOrder: 0,
          keywords: ['_OVERLAY2_ON', '_OVERLAY2BLENDMODE_ERODECHANNELONLY'],
          colors,
          values: baseValues,
          textures: {
            _MainTex: texture,
            _OverlayTexture1: texture,
            _OverlayTexture2: texture
          }
        },
        glow: {
          blend: [1, 10],
          sortOrder: 15,
          keywords: ['_OVERLAY1_ON'],
          colors: { ...colors, _Color: [0, 0, 0, 0] },
          values: baseValues,
          textures: { _MainTex: texture, _OverlayTexture1: texture }
        },
        particles: {
          blend: [5, 10],
          sortOrder: 5,
          keywords: [],
          colors,
          values: baseValues,
          textures: { _MainTex: texture, _DistortionTexture: texture }
        },
        sizes: { S: geometry, M: geometry, L: geometry }
      };
      return page.route('**/' + socketFx[attribute], (route) => {
        descriptors.push(attribute);
        return route.fulfill({ json: fx, headers });
      });
    })
  );
  return { descriptors, textureCount: () => textures };
}

test('covered cards render transparent socket layers and share immutable resources', async ({
  page
}) => {
  const { descriptors, textureCount } = await installSocketFixtures(page);
  await page.goto('/board');
  const board = page.locator('.bpp-board[data-has-socket-effects]');
  await board.scrollIntoViewIfNeeded();
  const overlays = board.locator('.bpp-card-socket-fx');
  await expect(overlays).toHaveCount(4);
  await expect
    .poll(() =>
      overlays.evaluateAll((nodes) =>
        nodes.map((node) => {
          const c = node as HTMLCanvasElement;
          if (!c.width) return null;
          const ctx = c.getContext('2d')!;
          const pixel = (y: number) =>
            Array.from(ctx.getImageData(c.width / 2, c.height * y, 1, 1).data);
          return [
            c.width / c.clientWidth,
            pixel(0.5)[3],
            pixel(0.1)[0],
            pixel(0.1)[2]
          ];
        })
      )
    )
    .toEqual([
      [2, 0, 255, 0],
      [2, 0, 255, 0],
      [2, 0, 0, 255],
      [2, 0, 0, 255]
    ]);
  expect(descriptors).toHaveLength(2);
  expect(textureCount()).toBe(1);
  const edgeAlpha = await overlays
    .first()
    .evaluate((node: HTMLCanvasElement) => {
      const ctx = node.getContext('2d')!;
      return [0, node.width - 1].map(
        (x) => ctx.getImageData(x, node.height / 2, 1, 1).data[3]
      );
    });
  expect(edgeAlpha).toEqual([0, 0]);
});

test('the socket gallery renders at 2.25 seconds even with reduced motion', async ({
  page
}) => {
  await installSocketFixtures(page);
  await page.addInitScript(() => {
    const draw = WebGL2RenderingContext.prototype.drawArrays;
    WebGL2RenderingContext.prototype.drawArrays = function (
      mode,
      first,
      count
    ) {
      const program = this.getParameter(this.CURRENT_PROGRAM);
      if (this.getUniformLocation(program, 'frame_OverlayTexture2')) {
        const seconds = this.getUniformLocation(program, 'seconds')!;
        document.documentElement.dataset.socketTime = String(
          this.getUniform(program, seconds)
        );
      }
      draw.call(this, mode, first, count);
    };
  });
  await page.goto('/enchantment-fx');
  const gallery = page.locator('.fx-gallery:has(.bpp-card-socket-fx)').first();
  const first = gallery.locator('.bpp-card-socket-fx').first();
  await first.scrollIntoViewIfNeeded();
  await expect(first).toHaveCSS('z-index', '-1');
  await expect(gallery.locator('.bpp-card-frame').first()).toHaveCSS(
    'z-index',
    '1'
  );
  const overlap = await gallery.locator('.bpp-card').evaluateAll((cards) =>
    cards.some((card) => {
      const fx = card
        .querySelector('canvas.bpp-card-socket-fx')!
        .getBoundingClientRect();
      return cards.some((other) => {
        if (other === card) return false;
        const frame = other
          .querySelector('.bpp-card-frame')!
          .getBoundingClientRect();
        return (
          fx.left < frame.right &&
          fx.right > frame.left &&
          fx.top < frame.bottom &&
          fx.bottom > frame.top
        );
      });
    })
  );
  expect(overlap).toBe(false);
  await expect(page.locator('html')).toHaveAttribute(
    'data-socket-time',
    '2.25',
    { timeout: 3000 }
  );
});

test('socket bleed stays underneath its own and neighboring tier frames', async ({
  page
}) => {
  await installSocketFixtures(page);
  await page.goto('/board?lang=en');
  const board = page.locator('.bpp-board[data-has-socket-effects]');
  const layers = board.locator('.bpp-board-card-fx');
  await expect(layers).toHaveCount(3);
  await expect(board.locator('.bpp-card-frame')).toHaveCount(4);
  await expect(layers.first()).toHaveCSS('z-index', '-1');
  await expect(board).toHaveCSS('isolation', 'isolate');
  await expect(layers.nth(1).locator('canvas')).toHaveCount(2);
  // Hit-test the actual paint order, even across the small gap between cards.
  await page.addStyleTag({
    content:
      '.bpp-card-socket-fx, .bpp-card-frame { pointer-events: auto !important }'
  });
  await expect(
    board.locator('.bpp-board-slot[data-occupied="false"]').first()
  ).toHaveCSS('z-index', '-2');
  await checkEdges(board.locator('.bpp-card'));
  await page.getByText('Minimal frames', { exact: true }).click();
  await expect(board.locator('.bpp-card-frame')).toHaveCount(0);
  await checkEdges(board.locator('.bpp-card'));
});

async function checkEdges(cards: Locator) {
  await cards.first().scrollIntoViewIfNeeded();
  const failures = await cards.evaluateAll((nodes) =>
    nodes.flatMap((card) => {
      const { left, right, top, bottom, width, height } =
        card.getBoundingClientRect();
      return [
        [left + 1, top + height / 2],
        [right - 1, top + height / 2],
        [left + width / 2, top + 1],
        [left + width / 2, bottom - 1]
      ].flatMap(([x, y]) => {
        const hit = document.elementFromPoint(x, y);
        return !hit || hit.matches('.bpp-card-socket-fx')
          ? [[x, y, hit?.className ?? null]]
          : [];
      });
    })
  );
  expect(failures).toEqual([]);
}

test('the board halo follows hover and keyboard focus', async ({ page }) => {
  await installSocketFixtures(page);
  await page.goto('/board');
  const halo = page.locator('.bpp-board-card-fx').first();
  const tile = page.locator('.bpp-board-card-fx + button.bpp-card').first();
  await tile.scrollIntoViewIfNeeded();
  await tile.focus();
  await expect(tile).toHaveCSS('scale', '1.06');
  await expect(halo).toHaveCSS('scale', '1.06');
  await expect.poll(() => halo.boundingBox()).toEqual(await tile.boundingBox());
  await tile.blur();
  await expect(halo).toHaveCSS('scale', 'none');
  await tile.hover();
  await expect(tile).toHaveCSS('translate', '0px -4px');
  await expect(halo).toHaveCSS('translate', '0px -4px');
  await expect.poll(() => halo.boundingBox()).toEqual(await tile.boundingBox());
});

test('standalone CSS tier gradients protect all four edges of named cards', async ({
  page
}) => {
  await installSocketFixtures(page);
  await page.goto('/cards');
  // Include the pseudo-element in hit testing; it repaints the CSS tier gradient.
  await page.addStyleTag({
    content:
      '.bpp-card-socket-fx, .bpp-card::after {pointer-events:auto!important}'
  });
  const verify = async (layout: string) => {
    const tile = page.locator(
      '.bpp-card[data-name-layout="' + layout + '"]:has(> .bpp-card-socket-fx)'
    );
    await expect(tile).toHaveCount(1);
    await expect(tile).toHaveCSS('isolation', 'isolate');
    await expect(tile.locator('.bpp-card-socket-fx')).toHaveCSS(
      'z-index',
      '-1'
    );
    const painted = await tile.evaluate((node) =>
      getComputedStyle(node, '::after').backgroundImage.includes(
        'linear-gradient'
      )
    );
    expect(painted).toBe(true);
    await checkEdges(tile);
  };
  await verify('below');
  await verify('beside');
});
