import { expect, test } from '@playwright/test';
import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import catalog from '../public/card-art/index.json';
import { encounters } from '../src/demo-data/encounters';
import { pages } from '../src/pages';

test('an encounter with a missing portrait layer can still open its composite art', async ({
  page
}) => {
  const { templateId } = encounters[0];
  await page.route(`**/${catalog.encounterArt[templateId].portrait}`, (route) =>
    route.abort()
  );
  await page.goto('/encounters?lang=en');
  const adira = page
    .getByRole('region', { name: 'Standalone tiles' })
    .getByRole('button', { name: /^Adira/ });
  const art = adira.locator('.bpp-encounter-art');
  const composite = art.locator(`img[src$="/${catalog.cards[templateId]}"]`);
  await expect
    .poll(() =>
      composite.evaluate((image: HTMLImageElement) => image.naturalWidth)
    )
    .toBeGreaterThan(0);
  await expect(art.locator('.bpp-encounter-portrait')).toHaveCount(0);
  await adira.click();
  await expect(page.getByRole('dialog', { name: 'Adira' })).toBeVisible();
});

for (const [key, title, en] of pages) {
  test(key, async ({ page }, info) => {
    const errors: string[] = [];
    page.on('console', (m) => {
      if (m.type() === 'error') errors.push(m.text());
    });
    page.on('pageerror', (e) => errors.push(e.message));
    await page.goto('/' + key);
    await expect(
      page.getByRole('heading', { level: 1, name: title, exact: true })
    ).toBeVisible();
    if (key === 'cards')
      await expect
        .poll(() =>
          page.locator('canvas').first().getAttribute('width').then(Number)
        )
        .toBeGreaterThan(0);
    if (key === 'encounters') {
      const demo = page.getByRole('region', { name: '独立展示' });
      const pyro = demo.getByRole('button', { name: /^火灵/ });
      const art = pyro.locator('.bpp-encounter-art');
      await expect(art).toHaveAttribute('data-layered', 'true');
      const portrait = art.locator('.bpp-encounter-portrait');
      await portrait.scrollIntoViewIfNeeded();
      await expect
        .poll(() =>
          portrait.evaluate((image: HTMLImageElement) => image.naturalWidth)
        )
        .toBeGreaterThan(0);
      const [actor, scenery] = await Promise.all([
        portrait.boundingBox(),
        art.locator('.bpp-encounter-scene').boundingBox()
      ]);
      expect(actor!.y).toBeLessThan(scenery!.y);
      expect(actor!.x + actor!.width / 2).toBeCloseTo(
        scenery!.x + scenery!.width / 2,
        1
      );
      await pyro.press('Enter');
      const dialog = page.getByRole('dialog', { name: '火灵' });
      await expect(dialog.locator('[data-layered]')).toBeVisible();
      await page.keyboard.press('Escape');
      await expect(dialog).toBeHidden();

      const lord = demo.getByRole('button', { name: /^废土领主/ });
      const fullBleedPortrait = lord.locator('img[data-full-bleed]');
      await expect(fullBleedPortrait).toBeVisible();
      const [portraitBox, frameBox] = await Promise.all([
        fullBleedPortrait.boundingBox(),
        lord.locator('.bpp-encounter-scene').boundingBox()
      ]);
      expect(portraitBox!.x).toBeLessThan(frameBox!.x);
      expect(portraitBox!.x + portraitBox!.width).toBeGreaterThan(
        frameBox!.x + frameBox!.width
      );
    }
    if (key === 'board') {
      const loadout = page.locator('.bpp-loadout').first();
      const board = loadout.locator('.bpp-board');
      const slots = board.locator('.bpp-board-slot');
      await expect(slots).toHaveCount(10);
      await expect(slots).toHaveText(Array.from({ length: 10 }, () => ''));
      await expect(board.locator('[data-occupied="false"]')).toHaveCount(2);
      const item = board.getByRole('button', { name: /机器人工厂/ });
      const segment = item.locator('..').locator('.bpp-board-span');
      const [box, start, end, tile] = await Promise.all([
        segment.boundingBox(),
        slots.nth(4).boundingBox(),
        slots.nth(6).boundingBox(),
        item.boundingBox()
      ]);
      expect(box!.x).toBeCloseTo(start!.x);
      expect(box!.x + box!.width).toBeCloseTo(end!.x + end!.width);
      expect(box!.y).toBeGreaterThan(tile!.y + tile!.height);
      const railColor = await segment.evaluate(
        (element) => getComputedStyle(element).backgroundColor
      );
      await page.keyboard.press('Tab');
      await item.focus();
      await expect(segment).not.toHaveCSS('background-color', railColor);
      await item.press('Enter');
      const itemDialog = page.getByRole('dialog', { name: '机器人工厂' });
      await expect(itemDialog).toBeVisible();
      await page.keyboard.press('Escape');
      await expect(itemDialog).toBeHidden();

      const skills = loadout.getByRole('list', { name: '技能' });
      await expect(skills.locator('.bpp-skill-name')).toHaveText([
        '炽焰重生',
        '缩短暴怒',
        '抛光加持',
        '持剪狂奔'
      ]);
      const extraSkill = skills.getByRole('button', { name: /枯萎之怒/ });
      await expect(extraSkill).toHaveCount(0);
      const expand = skills.getByRole('button', { name: '再显示 1 个技能' });
      await expand.click();
      await expect(extraSkill).toBeVisible();
      await skills.getByRole('button', { name: '收起技能' }).click();
      await expect(extraSkill).toHaveCount(0);

      const skill = skills.getByRole('button', { name: /缩短暴怒/ });
      const frame = skill.locator('.bpp-skill-tile');
      const icon = frame.locator('img');
      const [frameBox, iconBox] = await Promise.all([
        frame.boundingBox(),
        icon.boundingBox()
      ]);
      expect(frameBox!.width).toBeCloseTo(iconBox!.width);
      await expect(frame).toHaveCSS('outline-width', '3px');
      expect(
        await frame.evaluate((el) => getComputedStyle(el, '::after').content)
      ).toBe('none');
      const preview = page.locator('.bpp-card-preview');
      await skill.hover();
      await expect(
        preview.getByText('你的暴怒时间缩短', { exact: false })
      ).toBeVisible();
      await expect(preview.locator('.bpp-detail-art')).toHaveAttribute(
        'data-skill',
        'true'
      );
      await expect(preview.locator('.bpp-detail-tags')).toHaveCount(0);
      await skill.click();
      const dialog = page.getByRole('dialog', { name: '缩短暴怒' });
      const art = dialog.locator('.bpp-detail-art');
      await expect(art).toBeVisible();
      await expect(art).toHaveCSS('outline-width', '3px');
      await expect(dialog.locator('.bpp-detail-tags')).toHaveCount(0);
      expect(
        await art.evaluate((element) => {
          const { offsetWidth: width, offsetHeight: height } =
            element as HTMLElement;
          return (
            width === height &&
            parseFloat(getComputedStyle(element).borderRadius) >= width / 2
          );
        })
      ).toBe(true);
      await page.keyboard.press('Escape');
      await expect(dialog).toBeHidden();
    }
    if (key === 'run-replay') {
      const days = page.getByRole('navigation', { name: '按天切换' });
      const dayOne = days.getByRole('button', { name: /^第 1 天/ });
      const dayTwo = days.getByRole('button', { name: /^第 2 天/ });
      await expect(dayOne).toHaveAttribute('aria-current', 'true');
      await dayTwo.click();
      await expect(dayTwo).toHaveAttribute('aria-current', 'true');
      await expect(
        page.getByRole('heading', { name: '第 2 天', exact: true })
      ).toBeVisible();
      await dayOne.click();
      const firstFish = page
        .getByRole('button', { name: '购买 · 飞鱼', exact: true })
        .first();
      await firstFish.click();
      await expect(page.locator('.bpp-moment-title')).toHaveText(
        '第 1 天 · 第 1 小时 · 购买 · 飞鱼'
      );
      await page.getByRole('button', { name: '上一步' }).click();
      await expect(page.locator('.bpp-moment-title')).toContainText('刷新');
      await page.keyboard.press('ArrowDown');
      await expect(firstFish).toBeFocused();
    }
    if (key === 'icons') {
      const gameIcons = page.getByRole('region', { name: '游戏原生图标' });
      expect(
        (await gameIcons.locator('code').allTextContents()).sort()
      ).toEqual(Object.keys(catalog.icons).sort());
      const icon = gameIcons
        .getByRole('region', { name: '战斗效果' })
        .getByText('freeze', { exact: true })
        .locator('..')
        .locator('img');
      await expect
        .poll(() => icon.evaluate((img: HTMLImageElement) => img.naturalWidth))
        .toBeGreaterThan(0);
      const heroes = page.getByRole('region', { name: '英雄图标' });
      await expect(heroes.getByRole('listitem')).toHaveCount(8);
      await expect(heroes.getByRole('img', { name: '头像' })).toHaveCount(8);
      await expect(heroes.getByRole('img', { name: '徽章' })).toHaveCount(8);
      await expect
        .poll(() =>
          heroes
            .getByRole('img')
            .evaluateAll((images) =>
              images.every(
                (image) => (image as HTMLImageElement).naturalWidth > 0
              )
            )
        )
        .toBe(true);
    }
    expect(
      await page.evaluate(
        () => document.documentElement.scrollWidth <= innerWidth
      )
    ).toBe(true);
    const out = process.env.BPP_UI_DOCS_SCREENSHOTS;
    if (
      out &&
      ['overview', 'cards', 'encounters', 'run-replay'].includes(key)
    ) {
      mkdirSync(out, { recursive: true });
      await page.screenshot({
        path: join(out, key + '-' + info.project.name + '.png'),
        fullPage: true
      });
    }
    await page.getByRole('button', { name: 'English' }).click();
    await expect(
      page.getByRole('heading', { level: 1, name: en, exact: true })
    ).toBeVisible();
    expect(errors).toEqual([]);
  });
}
test('the art and name share a tier frame and open the same details', async ({
  page
}) => {
  await page.goto('/cards');
  const gallery = page.getByRole('region', { name: '竖排' });
  const tile = gallery.getByRole('button', { name: '皮皮虾 · 青铜' });
  const name = tile.getByText('皮皮虾', { exact: true });
  await expect(gallery.getByRole('button')).toHaveCount(3);
  await expect(tile.locator('.bpp-card-art')).toBeVisible();
  await expect(name).toBeVisible();
  await expect(tile.locator('.bpp-tier-label')).toHaveCSS(
    'clip-path',
    'inset(50%)'
  );
  const frames = await gallery
    .getByRole('button')
    .evaluateAll((cards) =>
      cards.map((card) =>
        getComputedStyle(card).getPropertyValue('--bpp-frame')
      )
    );
  expect(new Set(frames).size).toBe(2);

  const dialog = page.getByRole('dialog', { name: '卡牌详情' });
  await name.click();
  await expect(dialog.getByRole('heading', { name: '皮皮虾' })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();

  await tile.focus();
  await page.keyboard.press('Enter');
  await expect(dialog.getByRole('heading', { name: '皮皮虾' })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(tile).toBeFocused();
});
test('horizontal cards fit their content and join art to the frame', async ({
  page
}) => {
  await page.goto('/cards');
  const gallery = page.getByRole('region', { name: '横排' });
  const tiles = gallery.getByRole('button');
  await expect(tiles).toHaveCount(3);
  const widths = await tiles.evaluateAll((cards) =>
    cards.map((card) => card.getBoundingClientRect().width)
  );
  expect(new Set(widths).size).toBe(3);
  const artJoinsTheFrame = await tiles.evaluateAll((cards) =>
    cards.every((card) => {
      const art = card.querySelector<HTMLElement>('.bpp-card-face')!;
      const name = card.querySelector<HTMLElement>('.bpp-card-name')!;
      return (
        art.offsetLeft === 0 &&
        art.offsetTop === 0 &&
        art.offsetHeight === card.clientHeight &&
        name.offsetLeft === art.offsetWidth
      );
    })
  );
  expect(artJoinsTheFrame).toBe(true);
  const tile = gallery.getByRole('button', { name: '皮皮虾 · 青铜' });
  await expect(tile.locator('.bpp-tier-label')).toHaveCSS(
    'clip-path',
    'inset(50%)'
  );
  await tile.getByText('皮皮虾', { exact: true }).click();
  const dialog = page.getByRole('dialog', { name: '卡牌详情' });
  await expect(dialog.getByRole('heading', { name: '皮皮虾' })).toBeVisible();
});
test('hovering a card shows its detail beside it', async ({ page }) => {
  await page.goto('/cards');
  await page.locator('.gallery .bpp-card').first().hover();
  await expect(page.locator('.bpp-card-preview h2')).toBeVisible();
  await page.mouse.move(0, 0);
  await expect(page.locator('.bpp-card-preview')).toHaveCount(0);
});
test('one switch shows every enchantment in each detail', async ({ page }) => {
  await page.goto('/card-detail');
  const effects = page.locator('.bpp-card-detail .bpp-detail-enchant');
  await expect(effects).toHaveCount(0);
  await page.getByLabel('显示全部附魔').check();
  expect(await effects.count()).toBeGreaterThan(1);
  await page.reload();
  expect(await effects.count()).toBeGreaterThan(1);
});
test('reduced motion retains the rendered frame', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.goto('/cards');
  await expect
    .poll(() =>
      page.locator('canvas').first().getAttribute('width').then(Number)
    )
    .toBeGreaterThan(0);
});
test('unavailable material retains plain card art', async ({ page }) => {
  await page.route('**/card-art/fx-*.json', (route) => route.abort());
  await page.goto('/cards');
  const tile = page.locator('.gallery').nth(1).locator('.bpp-card').first();
  await expect
    .poll(() =>
      tile
        .locator('.bpp-card-art')
        .evaluate((i) => (i as HTMLImageElement).naturalWidth)
    )
    .toBeGreaterThan(0);
  await expect(tile.locator('canvas')).toHaveAttribute('width', '0');
});
test('all enchantments render WebGL effects and Tiny reduces width by one slot', async ({
  page
}) => {
  await page.goto('/cards');
  const tiles = page.locator('.gallery').nth(1).locator('.bpp-card');
  await expect(tiles).toHaveCount(17);
  // IntersectionObserver prepares each canvas once it enters the viewport.
  for (let i = 0; i < 17; i++) {
    const tile = tiles.nth(i);
    // eslint-disable-next-line no-await-in-loop
    await tile.scrollIntoViewIfNeeded();
    // eslint-disable-next-line no-await-in-loop
    await expect
      .poll(() => tile.locator('canvas').getAttribute('width').then(Number))
      .toBeGreaterThan(0);
  }
  const tinyMedium = page.getByRole('button', { name: '降落伞 · 钻石 · 迷你' });
  const tinyLarge = page.getByRole('button', {
    name: '霜绝祭坛 · 传奇 · 迷你'
  });
  await expect(tinyMedium).toHaveAttribute('data-size', '1');
  await expect(tinyLarge).toHaveAttribute('data-size', '2');
  await tinyMedium.scrollIntoViewIfNeeded();
  await tinyMedium.hover();
  await expect(
    page.locator('.bpp-card-preview .bpp-detail-art')
  ).toHaveAttribute('data-size', '1');
  await expect(
    page.locator('.bpp-card-preview .bpp-detail-tags')
  ).toContainText('小型');
});
