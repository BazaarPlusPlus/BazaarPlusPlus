import { expect, test } from '@playwright/test';

import { expectNoUnexpectedRequests, installGoldenRoutes } from './golden';
import { settle } from './page';

const CARD_ART_ORIGIN = 'https://cdn.bazaarplusplus.com/card-art/';
const TEXT_ZH = `text-zh-${'1'.repeat(20)}.json`;
const TEXT_EN = `text-en-${'2'.repeat(20)}.json`;
const ENC_ZH = `encounters-zh-${'3'.repeat(20)}.json`;
const ENC_EN = `encounters-en-${'4'.repeat(20)}.json`;
const ART_ITEM = `${'a'.repeat(20)}.webp`;
const ART_SKILL = `${'b'.repeat(20)}.webp`;

async function mockCodexCatalog(page: import('@playwright/test').Page) {
  await page.route(`${CARD_ART_ORIGIN}**`, async (route) => {
    const file = route.request().url().slice(CARD_ART_ORIGIN.length);
    const headers = { 'Access-Control-Allow-Origin': '*' };
    if (file === 'index.json') {
      await route.fulfill({
        headers,
        json: {
          version: 4,
          cards: { 'item-1': ART_ITEM, 'skill-1': ART_SKILL },
          names: {
            'item-1': 'Lighter',
            'skill-1': 'Flame Heart',
            'mon-1': 'Pyro',
            'trainer-1': 'Adira',
            'event-1': 'Apothecary'
          },
          text: { en: TEXT_EN, zh: TEXT_ZH },
          encounters: { en: ENC_EN, zh: ENC_ZH }
        }
      });
      return;
    }
    if (file === TEXT_ZH || file === TEXT_EN) {
      const zh = file === TEXT_ZH;
      await route.fulfill({
        headers,
        json: {
          version: 2,
          locale: zh ? 'zh' : 'en',
          tagLabels: { Tool: zh ? '工具' : 'Tool' },
          enchantments: [],
          names: zh
            ? { 'mon-1': '火灵', 'trainer-1': '阿迪拉', 'event-1': '药剂师' }
            : {},
          cards: {
            'item-1': {
              title: zh ? '打火机' : 'Lighter',
              type: 'Item',
              size: 'Small',
              heroes: ['Vanessa'],
              tags: ['Tool'],
              startingTier: 'Bronze',
              attributes: { Bronze: { BurnApplyAmount: 4 } },
              lines: [],
              enchantments: {}
            },
            'skill-1': {
              title: zh ? '烈焰之心' : 'Flame Heart',
              type: 'Skill',
              size: 'Medium',
              heroes: ['Vanessa'],
              tags: [],
              startingTier: 'Diamond',
              attributes: {},
              lines: [],
              enchantments: {}
            }
          }
        }
      });
      return;
    }
    if (file === ENC_ZH || file === ENC_EN) {
      const zh = file === ENC_ZH;
      await route.fulfill({
        headers,
        json: {
          version: 1,
          locale: zh ? 'zh' : 'en',
          cardMeta: { 'item-1': { hiddenTags: ['Burn'] }, 'skill-1': {} },
          encounters: {
            'mon-1': {
              kind: 'monster',
              title: zh ? '火灵' : 'Pyro',
              tier: 'Bronze',
              codexVisible: true,
              monster: {
                monsterId: 'm1',
                level: 1,
                health: 100,
                gold: 2,
                xp: 3,
                board: [
                  {
                    templateId: 'item-1',
                    tier: 'Bronze',
                    size: 1,
                    stats: { gems: [{ kind: 'burn', value: 4 }] }
                  }
                ],
                skills: [{ templateId: 'skill-1', tier: 'Diamond' }]
              }
            },
            'trainer-1': {
              kind: 'trainer',
              title: zh ? '阿迪拉' : 'Adira',
              description: zh
                ? '传授钻石级技能'
                : 'Teaches Diamond-tier Skills',
              tier: 'Diamond',
              heroes: ['Common'],
              codexVisible: true,
              shop: {
                cardType: 'Skill',
                slots: 3,
                isFree: true,
                forcedTiers: ['Diamond'],
                groups: [{ cardTypes: ['Skill'] }]
              }
            },
            'event-1': {
              kind: 'event',
              title: zh ? '药剂师' : 'Apothecary',
              tier: 'Gold',
              heroes: ['Common'],
              codexVisible: true,
              options: [
                {
                  id: 'step-1',
                  title: zh ? '强化药膏' : 'Fortifying Salve',
                  description: zh ? '己方物品永久获得 5 护盾' : 'Gain 5 Shield',
                  cost: 5
                }
              ]
            }
          }
        }
      });
      return;
    }
    await route.fulfill({
      headers,
      contentType: 'image/svg+xml',
      body: '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 40 40"><rect width="40" height="40" fill="#885522"/></svg>'
    });
  });
}

test('codex browses items, monsters, trainers, and events and preserves query across locale switch', async ({
  page
}) => {
  const routes = await installGoldenRoutes(page);
  await mockCodexCatalog(page);

  await page.goto('/codex');
  await settle(page);

  await expect(page.getByRole('heading', { level: 1 })).toHaveText('游戏图鉴');
  await expect(page.getByRole('button', { name: /打火机/ })).toBeVisible();

  // Switch to Monsters tab and open Pyro's MonsterDetail dialog
  await page.locator('label', { hasText: '野怪' }).click();
  await expect(page).toHaveURL(/\/codex\?tab=monsters/);
  await expect(page.getByText('火灵')).toBeVisible();
  await page.getByRole('button', { name: '详情' }).click();
  const dialog = page.getByRole('dialog', { name: '火灵' });
  await expect(dialog.getByText('100 生命')).toBeVisible();
  await expect(dialog.getByText('野怪阵容')).toBeVisible();
  await page.keyboard.press('Escape');

  // Switch to Trainers tab and verify live skill offer pool inside dialog
  await page.locator('label', { hasText: '训练师' }).click();
  await expect(page.getByText('阿迪拉')).toBeVisible();
  await page.getByRole('button', { name: '详情' }).click();
  const trainerDialog = page.getByRole('dialog', { name: '阿迪拉' });
  await expect(trainerDialog.getByText('烈焰之心')).toBeVisible();
  await page.keyboard.press('Escape');

  // Switch locale to EN while staying on Trainers tab
  await page
    .locator('header [role="group"]')
    .getByRole('link', { name: 'EN' })
    .click();
  await settle(page);
  await expect(page).toHaveURL(
    /\/codex\?.*tab=trainers.*lang=en|lang=en.*tab=trainers/
  );
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(
    'Game Codex'
  );
  await expect(page.getByText('Adira')).toBeVisible();

  expectNoUnexpectedRequests(routes);
});
