import { expect, test } from './card-art';
import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import catalog from './fixtures/card-art/index.json';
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

test('the replay keeps its navigation in place and opens each step at its content', async ({
  page
}) => {
  await page.goto('/run-replay');
  const timeline = page.locator('.bpp-replay-steps');
  const pane = page.locator('.bpp-moment');
  const navigation = pane.locator('.bpp-moment-nav');
  const context = navigation.locator('.bpp-moment-nav-context');
  const actionIcon = pane.locator('.bpp-moment-action-icon [data-icon]');
  const position = () =>
    pane.evaluate((element) => {
      const paneTop = element.getBoundingClientRect().top;
      const nav = element
        .querySelector('.bpp-moment-nav')!
        .getBoundingClientRect();
      return {
        clientWidth: element.clientWidth,
        navTop: nav.top - paneTop,
        navHeight: nav.height
      };
    });
  await expect(actionIcon).toHaveAttribute('data-icon', 'start');
  await expect(context).toHaveText('第 1 天');
  await expect(navigation).toContainText('1 / 296');
  await expect(pane.locator('.bpp-moment-heading')).toHaveCSS('height', '1px');
  const loadout = pane.locator('.bpp-loadout');
  await expect(loadout.getByRole('region', { name: '阵容' })).toBeVisible();
  await expect(loadout.getByRole('region', { name: '技能' })).toBeVisible();
  await expect(loadout.getByRole('heading')).toHaveCount(0);
  const initial = await position();
  const timelinePosition = () =>
    timeline.evaluate((element) => ({
      top: element.getBoundingClientRect().top,
      height: element.clientHeight,
      contentHeight: element.scrollHeight,
      scrollTop: element.scrollTop
    }));
  async function checkStep(name: string | RegExp, icon: string) {
    const before = await timelinePosition();
    await pane.evaluate((element) => (element.scrollTop = 80));
    await timeline
      .getByRole('button', { name, exact: true })
      .first()
      .evaluate((element) => (element as HTMLButtonElement).click());
    await expect(actionIcon).toHaveAttribute('data-icon', icon);
    await expect
      .poll(() => pane.evaluate((element) => element.scrollTop))
      .toBe(0);
    await expect.poll(position).toEqual(initial);
    await expect.poll(timelinePosition).toEqual(before);
  }
  const choiceHead = pane.locator('.bpp-moment-choice-head');
  const alternatives = page.locator('.bpp-replay-alternatives');
  const marker = alternatives.locator('.bpp-replay-alternatives-marker');
  const options = alternatives.getByRole('list', { name: '其余 2 个候选项' });
  const firstOptionX = async () =>
    (await alternatives.getByRole('listitem').first().boundingBox())!.x;
  await expect(options).toHaveCount(0);
  await checkStep('选择 · 安德', 'choose');
  await expect(context).toHaveText('第 1 天 · 第 1 小时');
  await expect(options.getByRole('listitem')).toHaveCount(2);
  await expect(marker).toHaveText('未选');
  await expect(alternatives).not.toContainText('其余 2 个候选项');
  const optionsX = await firstOptionX();
  await expect(options).toContainText('奇异蘑菇');
  await expect(options).not.toContainText('安德');
  await expect(choiceHead.locator('.bpp-encounter-tile')).toHaveCount(0);

  await checkStep('购买 · 皮皮虾', 'purchase');
  await expect(options).not.toContainText('奇异蘑菇');
  await expect(choiceHead.locator('.bpp-encounter-tile')).toHaveCount(1);
  await expect(pane.getByRole('list', { name: '当时候选项' })).toHaveCount(0);
  await expect(options.getByRole('listitem')).toHaveCount(2);
  expect(await firstOptionX()).toBeCloseTo(optionsX);
  await expect(options).toContainText('刺刀');
  await expect(options.locator('.bpp-run-stat-value')).toHaveText(['2', '2']);
  await options.getByRole('button', { name: /淬锋钢/ }).click();
  await expect(page.getByRole('dialog', { name: '淬锋钢' })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(actionIcon).toHaveAttribute('data-icon', 'purchase');

  await checkStep('刷新', 'refresh');
  await expect(options).toHaveCount(0);
  const rerollResults = alternatives.getByRole('list', { name: '刷新结果' });
  await expect(rerollResults.getByRole('listitem')).toHaveCount(3);
  await expect(marker).toHaveText('刷新');
  await expect(alternatives).not.toContainText('刷新结果');
  expect(await firstOptionX()).toBeCloseTo(optionsX);
  await expect(rerollResults).toContainText('飞鱼');
  await expect(rerollResults.locator('.bpp-run-stat-value')).toHaveText([
    '2',
    '2',
    '2'
  ]);
  const rerolledFish = rerollResults.getByRole('button', { name: /飞鱼/ });
  await page.mouse.move(0, 0);
  await rerolledFish.hover();
  await expect(rerolledFish).toHaveCSS('scale', 'none');
  await expect(rerolledFish).toHaveCSS('translate', 'none');
  const [fishBox, railBox] = await Promise.all([
    rerolledFish.boundingBox(),
    rerollResults.boundingBox()
  ]);
  expect(fishBox!.x - railBox!.x).toBeGreaterThanOrEqual(4);
  await expect(page.locator('.bpp-card-preview h2')).toHaveText('飞鱼');
  await expect(pane.getByRole('list', { name: '刷新出的候选项' })).toHaveCount(
    0
  );
  await checkStep('获得 · 食人鱼', 'gain');
  await expect(rerollResults).toHaveCount(0);
  await expect(options.getByRole('listitem')).toHaveCount(2);
  await expect(options).not.toContainText('食人鱼');
  await expect(pane.getByRole('list', { name: '当时候选项' })).toHaveCount(0);
  await checkStep(/Opponent 1/, 'fight');
});

test('the daily changes row keeps the replay panes in place across days', async ({
  page
}) => {
  await page.goto('/run-replay');
  const days = page.getByRole('navigation', { name: '按天切换' });
  const changes = page.locator('.bpp-day-summary-diffs');
  const pane = page.locator('.bpp-moment');
  const position = async () => ({
    rowHeight: (await changes.boundingBox())?.height,
    paneTop: (await pane.boundingBox())?.y
  });

  await expect(changes).toHaveText('暂无变更记录');
  const initial = await position();
  await days.getByRole('button', { name: /^第 2 天/ }).click();
  await expect(changes.locator('.bpp-card').first()).toBeVisible();
  await expect.poll(position).toEqual(initial);

  await days.getByRole('button', { name: /^第 8 天/ }).click();
  await expect(changes.locator('[data-diff="enchanted"]')).toBeAttached();
  await expect.poll(position).toEqual(initial);
});

test('wide run replay keeps the date and board visible while the decisions scroll', async ({
  page
}) => {
  test.skip((page.viewportSize()?.width ?? 0) < 1000, 'Requires two columns');
  await page.setViewportSize({ width: 1200, height: 820 });
  await page.goto('/run-replay');
  const replay = page.locator('.bpp-replay');
  const decisions = replay.locator('.bpp-replay-steps');
  await expect(decisions).toBeVisible();
  const position = () =>
    replay.evaluate((element) => ({
      bottom: element.parentElement!.getBoundingClientRect().bottom,
      dateTop: element
        .querySelector('.bpp-replay-header')!
        .getBoundingClientRect().top,
      boardTop: element.querySelector('.bpp-moment')!.getBoundingClientRect()
        .top,
      pageScroll: window.scrollY
    }));
  const initial = await position();
  expect(initial.bottom).toBeLessThanOrEqual(820);

  await decisions.hover();
  await page.mouse.wheel(0, 4000);
  await expect
    .poll(() =>
      decisions.evaluate((el) => {
        return el.scrollHeight - el.clientHeight - el.scrollTop;
      })
    )
    .toBeLessThanOrEqual(1);
  await page.mouse.wheel(0, 400);
  const battle = decisions.getByRole('button', { name: /Opponent 1/ });
  await battle.press('ArrowUp');
  await page.keyboard.press('ArrowDown');
  await expect(page.locator('.bpp-moment-title')).toHaveAccessibleName(
    '第 1 天 · 第 6 小时 · PvP'
  );
  await expect(battle).toBeFocused();
  expect(await position()).toEqual(initial);

  const dayTwo = page.getByRole('button', { name: /^第 2 天/ });
  await dayTwo.click();
  const nextBattle = decisions.getByRole('button', { name: /Opponent 2/ });
  await expect(nextBattle).toHaveAttribute('aria-current', 'true');
  await expect(nextBattle).toBeInViewport({ ratio: 0.9 });
  await expect(dayTwo).toBeFocused();
  expect(await position()).toEqual(initial);

  await decisions.evaluate((el) => (el.scrollTop = 0));
  await dayTwo.click();
  await expect(nextBattle).toBeInViewport({ ratio: 0.9 });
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
    if (key === 'foundations') {
      await expect(page.getByText('--bpp-bg-canvas')).toBeVisible();
      await expect(page.getByText('--bpp-card-gem-damage')).toHaveCount(0);
      await expect(page.getByText('--bpp-ingame-backdrop')).toHaveCount(0);
    }
    if (key === 'form-controls') {
      await page.getByLabel('搜索卡牌').fill('飞鱼');
      await page.getByLabel('品阶筛选').selectOption('Gold');
      const burnPill = page.getByRole('button', { name: '灼烧' });
      await expect(burnPill).toHaveAttribute('aria-pressed', 'false');
      await burnPill.click();
      await expect(burnPill).toHaveAttribute('aria-pressed', 'true');
      await expect(page.locator('main')).toContainText(
        '“飞鱼” · 黄金 · 武器、灼烧'
      );
    }
    if (key === 'cards') {
      await expect
        .poll(() =>
          page.locator('canvas').first().getAttribute('width').then(Number)
        )
        .toBeGreaterThan(0);
      const nativeStats = page.getByRole('region', {
        name: '原生 2D 卡框（含高弹药折叠）'
      });
      await expect(
        nativeStats.locator('.bpp-card-stats[data-mode="native"]')
      ).toHaveCount(3);
      await expect(
        nativeStats.locator('.bpp-card-ammo[data-compact="true"]')
      ).toHaveText('8/10');
      const flatStats = page.getByRole('region', {
        name: '列表模式（精简徽章）'
      });
      await expect(
        flatStats.locator('.bpp-card-stats[data-mode="flat"]')
      ).toHaveCount(3);
      await expect(
        flatStats.locator('.bpp-card-stat-pill').first()
      ).toBeVisible();
    }
    if (key === 'encounters') {
      const demo = page.getByRole('region', { name: '独立展示' });
      const rewards = demo.locator('.bpp-reward-art');
      await expect(rewards).toHaveCount(3);
      await expect(rewards.first().locator('.bpp-card-art')).toBeVisible();
      await expect(
        page.locator('#encounter-compact + ul .bpp-reward-art[data-compact]')
      ).toHaveCount(3);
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
      const item = board.getByRole('button', { name: /火炮阵列/ });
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
      const itemDialog = page.getByRole('dialog', { name: '火炮阵列' });
      await expect(itemDialog).toBeVisible();
      await page.keyboard.press('Escape');
      await expect(itemDialog).toBeHidden();

      const skills = loadout.getByRole('list', { name: '技能' });
      await expect(skills.locator('.bpp-skill-name')).toHaveText([
        '炽焰重生',
        '缩短暴怒',
        '抛光加持',
        '持剪狂奔',
        '枯萎之怒'
      ]);
      const extraSkill = skills.getByRole('button', { name: /枯萎之怒/ });
      const skillOverflow = await skills.evaluate(
        (element) => element.scrollWidth > element.clientWidth
      );
      expect(skillOverflow).toBe((page.viewportSize()?.width ?? 0) < 600);
      if (skillOverflow) {
        await skills.focus();
        await skills.press('ArrowRight');
        await expect
          .poll(() => skills.evaluate((el) => el.scrollLeft))
          .toBeGreaterThan(0);
        await extraSkill.focus();
      }
      await expect(extraSkill).toBeInViewport({ ratio: 0.95 });
      if (skillOverflow) await extraSkill.blur();

      const socketBoard = page.locator(
        '.bpp-board[data-has-socket-effects="true"]'
      );
      await expect(socketBoard).toHaveCount(1);
      await expect(
        socketBoard.locator('.bpp-board-socket-slot[data-slot="3"]')
      ).toHaveAttribute('style', /grid-column: 4/);
      const shieldNote = socketBoard.getByRole('button', {
        name: '音符 D（护盾）'
      });
      await expect(shieldNote).toBeVisible();
      await expect(
        shieldNote.locator(
          '.bpp-socket-effect-icon img, .bpp-socket-effect-icon-fallback'
        )
      ).toHaveCount(1);
      await expect(
        socketBoard.getByRole('button', { name: '火位' })
      ).toBeVisible();
      await expect(
        socketBoard.getByRole('button', { name: '冰位' })
      ).toBeVisible();
      await shieldNote.hover();
      const socketTooltip = page.getByRole('tooltip');
      await expect(socketTooltip).toContainText('音符 D（护盾）');
      await expect(socketTooltip).toContainText('10%');

      const skill = skills.getByRole('button', { name: /缩短暴怒/ });
      const frame = skill.locator('.bpp-skill-tile');
      await expect(frame).toHaveAttribute('data-frame', 'native');
      const icon = frame.locator('.bpp-card-art');
      const frameOverlay = frame.locator('.bpp-skill-frame');
      await expect(frameOverlay).toBeVisible();
      const [frameBox, iconBox, overlayBox] = await Promise.all([
        frame.boundingBox(),
        icon.boundingBox(),
        frameOverlay.boundingBox()
      ]);
      expect(iconBox!.width).toBeCloseTo(frameBox!.width, 0);
      expect(overlayBox!.width / frameBox!.width).toBeCloseTo(1.58, 1);
      expect(
        overlayBox!.x +
          overlayBox!.width / 2 -
          (frameBox!.x + frameBox!.width / 2)
      ).toBeCloseTo(0, 0);
      expect(
        overlayBox!.y +
          overlayBox!.height / 2 -
          (frameBox!.y + frameBox!.height / 2)
      ).toBeCloseTo(0, 0);
      expect(
        await frame.evaluate((el) => getComputedStyle(el, '::after').content)
      ).toBe('none');
      const preview = page.locator('.bpp-card-preview');
      await skill.hover();
      await expect(
        preview.getByText('你的暴怒时间缩短', { exact: false })
      ).toBeVisible();
      await expect(preview).not.toContainText('不可用');
      const [row, popup] = await Promise.all([
        skills.boundingBox(),
        preview.boundingBox()
      ]);
      expect(
        popup!.y >= row!.y + row!.height || popup!.y + popup!.height <= row!.y
      ).toBe(true);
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
    if (key === 'card-detail') {
      const socketDetail = page.locator('.bpp-socket-effect-detail');
      await expect(socketDetail).toBeVisible();
      await expect(socketDetail).toContainText('音符 F（加速）');
      await expect(socketDetail).toContainText('10%');
    }
    if (key === 'run-replay') {
      const days = page.getByRole('navigation', { name: '按天切换' });
      const dayOne = days.getByRole('button', { name: /^第 1 天/ });
      const dayTwo = days.getByRole('button', { name: /^第 2 天/ });
      await expect(dayOne).toHaveAttribute('aria-current', 'true');
      await expect(dayOne).toHaveAccessibleName(
        '第 1 天 · Opponent 1 · 传说 · 胜'
      );
      await expect(dayOne.getByRole('img', { name: '传说' })).toHaveAttribute(
        'src',
        new RegExp(catalog.icons['rank-legendary'] + '$')
      );
      await expect(dayOne.locator('[data-icon="battle-win"]')).toBeVisible();
      await expect(
        days
          .getByRole('button', { name: /^第 4 天/ })
          .locator('[data-icon="battle-loss"]')
      ).toHaveCount(1);
      await expect(
        page.locator('.bpp-visit-head[data-compact]').first()
      ).toContainText('整备阶段');
      await dayTwo.click();
      await expect(dayTwo).toHaveAttribute('aria-current', 'true');
      await expect(page.locator('.bpp-moment-title')).toHaveAccessibleName(
        '第 2 天 · 第 6 小时 · PvP'
      );
      await expect(
        page.getByRole('heading', { name: '第 2 天', exact: true })
      ).toBeVisible();
      await dayOne.click();
      const firstFish = page
        .getByRole('button', { name: '购买 · 飞鱼', exact: true })
        .first();
      await firstFish.click();
      await expect(page.locator('.bpp-moment-title')).toHaveAccessibleName(
        '第 1 天 · 第 1 小时 · 购买 · 飞鱼'
      );
      await expect(page.locator('.bpp-moment-totals dd')).toHaveText([
        '9',
        '300',
        '1'
      ]);
      const fourthHour = page.locator('.bpp-replay-hour').filter({
        has: page.getByRole('heading', { name: '第 4 小时', exact: true })
      });
      await expect(fourthHour).toHaveCount(1);
      await expect(fourthHour.locator('.bpp-hour-visits > li')).toHaveCount(3);
      await page.getByRole('button', { name: '上一步' }).click();
      await expect(page.locator('.bpp-moment-title')).toContainText('刷新');
      const refreshFee = page
        .locator('.bpp-decision-row')
        .filter({
          has: page.getByRole('button', { name: '刷新', exact: true })
        })
        .first()
        .locator('[title="花费 2 金币"] .bpp-run-stat-value');
      await expect(refreshFee).toHaveText('2');
      await page.keyboard.press('ArrowDown');
      await expect(firstFish).toBeFocused();
      await firstFish.press('ArrowDown');
      const secondHour = page.locator('.bpp-replay-hour').filter({
        has: page.getByRole('heading', { name: '第 2 小时', exact: true })
      });
      await expect(
        secondHour.getByRole('button', { name: '选择 · 丛林遗迹', exact: true })
      ).toBeFocused();
      const sixthHour = page.locator('.bpp-replay-hour').filter({
        has: page.getByRole('heading', { name: '第 6 小时 PvP', exact: true })
      });
      const pvpVisit = sixthHour.locator('.bpp-visit[data-kind="pvp"]');
      await expect(pvpVisit.locator('.bpp-visit-head')).toContainText(
        'Opponent 1'
      );
      await expect(pvpVisit.locator('.bpp-decision-row')).toHaveCount(0);
      const battle = pvpVisit.getByRole('button', { name: /Opponent 1/ });
      await battle.click();
      await expect(battle).toHaveAttribute('aria-current', 'true');
      await expect(page.locator('.bpp-moment-title')).toHaveAccessibleName(
        '第 1 天 · 第 6 小时 · PvP'
      );

      await days.getByRole('button', { name: /^第 7 天/ }).click();
      await expect(
        page.locator('.bpp-combat-matchup .bpp-rank-badge')
      ).toHaveText('传说562');
      await expect(sixthHour.locator('.bpp-hour-visits > li')).toHaveCount(2);
      await expect(
        sixthHour.locator('.bpp-visit[data-kind="encounter"]')
      ).toHaveCount(1);

      await days.getByRole('button', { name: /^第 3 天/ }).click();
      const matchup = page.locator('.bpp-combat-matchup');
      const opponent = matchup.getByRole('group', {
        name: '对手',
        exact: true
      });
      const player = matchup.getByRole('group', { name: '我方', exact: true });
      await expect(opponent).toContainText('Opponent 3');
      await expect(player.getByRole('img', { name: 'Vanessa' })).toBeVisible();
      await expect(player).not.toContainText('Vanessa');
      await expect(opponent).not.toContainText('Jules');
      const rank = opponent.locator('.bpp-rank-badge');
      await expect(rank.locator('img')).toHaveAttribute(
        'src',
        new RegExp(catalog.icons['rank-bronze'] + '$')
      );
      await expect(rank).toHaveText('青铜500');
      await expect(opponent.locator('.bpp-outcome-badge')).toHaveCount(0);
      await expect(player.locator('.bpp-outcome-badge')).toHaveText('胜');
      const [playerHeader, opponentHeader] = await Promise.all([
        player.boundingBox(),
        opponent.boundingBox()
      ]);
      expect(playerHeader!.x).toBeLessThan(opponentHeader!.x);
      const opponentBoard = matchup.getByRole('region', { name: '对手阵容' });
      const playerBoard = matchup.getByRole('region', { name: '我方阵容' });
      await expect(
        matchup.getByRole('heading', { name: /^(对手|我方)阵容$/ })
      ).toHaveCount(0);
      await expect(opponentBoard.locator('.bpp-board-slot')).toHaveCount(10);
      await expect(playerBoard.locator('.bpp-board-slot')).toHaveCount(10);
      const [opponentSkillsBox, opponentBox, playerBox, playerSkillsBox] =
        await Promise.all([
          matchup.getByRole('region', { name: '对手技能' }).boundingBox(),
          opponentBoard.locator('.bpp-board').boundingBox(),
          playerBoard.locator('.bpp-board').boundingBox(),
          matchup.getByRole('region', { name: '我方技能' }).boundingBox()
        ]);
      expect(opponentBox!.width).toBeCloseTo(playerBox!.width);
      expect(
        opponentSkillsBox!.y + opponentSkillsBox!.height
      ).toBeLessThanOrEqual(opponentBox!.y);
      expect(playerBox!.y + playerBox!.height).toBeLessThanOrEqual(
        playerSkillsBox!.y
      );
      const statsBox = await page.locator('.bpp-moment-totals').boundingBox();
      expect(playerSkillsBox!.y).toBeLessThan(statsBox!.y);
      const changes = page.locator('.bpp-day-summary-diffs');
      await expect(
        changes.locator(
          '[data-diff="added"] .bpp-card[data-name-layout="beside"]'
        )
      ).toHaveCount(3);
      await expect(
        changes.locator('.bpp-day-diff-label [data-icon]')
      ).toHaveCount(4);
      await expect(
        changes.locator('[data-diff="removed"] [data-icon="sale"]')
      ).toBeVisible();
      const skill = changes.getByRole('button', { name: /化学燃焰/ });
      await expect(skill.locator('.bpp-skill-tile')).toBeVisible();
      const changedCard = changes.locator('.bpp-card').first();
      await expect(skill).toHaveCSS(
        'height',
        await changedCard.evaluate((el) => getComputedStyle(el).height)
      );
      const restingCard = await changedCard.boundingBox();
      await changedCard.hover();
      await expect
        .poll(async () => {
          const [row, hoveredCard] = await Promise.all([
            changes.boundingBox(),
            changedCard.boundingBox()
          ]);
          return (
            !!row &&
            !!hoveredCard &&
            !!restingCard &&
            hoveredCard.y < restingCard.y &&
            hoveredCard.y - row.y >= 8
          );
        })
        .toBe(true);
      await skill.click();
      const skillDetail = page.getByRole('dialog', { name: /化学燃焰/ });
      await expect(skillDetail).toBeVisible();
      await page.keyboard.press('Escape');
      await expect(skillDetail).toBeHidden();

      async function expectDayEnchantment(day: number, enchant: string) {
        await days
          .getByRole('button', { name: new RegExp(`^第 ${day} 天`) })
          .click();
        const enchanted = changes.locator('[data-diff="enchanted"]');
        await expect(enchanted.locator('.bpp-day-diff-label')).toHaveText(
          '附魔'
        );
        await expect(
          enchanted.locator(`.bpp-card[data-compact] .bpp-enchant-${enchant}`)
        ).toHaveCount(1);
      }
      await expectDayEnchantment(8, 'fiery');
      await expectDayEnchantment(10, 'turbo');
      await expectDayEnchantment(13, 'shielded');
      await expect(
        page.locator(
          '.bpp-visit-totals [title="+800 生命"] .bpp-run-stat-value'
        )
      ).toHaveText('+800');
      await expect(
        page.locator(
          '.bpp-visit-totals [title="金币变化 −2"] .bpp-run-stat-value'
        )
      ).toHaveText('−2');
      await page
        .getByRole('button', { name: '学会 · 高伤打击', exact: true })
        .click();
      const alternatives = page
        .locator('.bpp-replay-alternatives')
        .getByRole('list', { name: '其余 2 个候选项' });
      await expect(alternatives.locator('.bpp-skill-name')).toHaveText([
        '闪点引信',
        '绝望打击'
      ]);
      await expect(alternatives.locator('.bpp-run-stat-value')).toHaveText([
        '20',
        '20'
      ]);
      await expect(page.getByRole('list', { name: '当时候选项' })).toHaveCount(
        0
      );

      await days.getByRole('button', { name: /^第 12 天/ }).click();
      await page
        .getByRole('button', { name: '出售 · 飞镖发射器', exact: true })
        .click();
      const loadout = page.locator('.bpp-moment .bpp-loadout');
      await expect(loadout.locator('.bpp-board-slot')).toHaveCount(10);
      const widths = await loadout.evaluate((element) => {
        const strip = element.querySelector('.bpp-skill-strip')!;
        return {
          loadoutOverflows: element.scrollWidth > element.clientWidth,
          skillsOverflow: strip.scrollWidth > strip.clientWidth
        };
      });
      expect(widths).toEqual({
        loadoutOverflows: false,
        skillsOverflow: true
      });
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
    await page.getByRole('button', { name: 'EN', exact: true }).click();
    await expect(
      page.getByRole('heading', { level: 1, name: en, exact: true })
    ).toBeVisible();
    if (key === 'run-replay') {
      const daySeven = page.getByRole('button', { name: /^Day 7\b/ });
      await expect(daySeven).toHaveAccessibleName(/Legendary/);
      await daySeven.click();
      await expect(
        page.locator('.bpp-combat-matchup .bpp-rank-badge')
      ).toHaveText('Legendary562');
    }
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
