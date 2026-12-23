import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import { expect, test, type Page } from '@playwright/test';

import {
  LINKED_ME,
  SAMPLE_RUN_ID,
  SAMPLE_TEMPLATE_IDS,
  SIGNED_OUT,
  STREAM_RUN_ID,
  UNLINKED_ME,
  apiError,
  mockAccountApi,
  mockCardArt,
  runDetailHandlers,
  runSummary,
  sampleRecords,
  streamRunHandlers
} from './account-api';
import {
  REVIEW_CRAB_ID,
  REVIEW_UNKNOWN_ID,
  SHARE_ID,
  sampleRunReview,
  sampleSharedReview
} from '../test/fixtures/run-review';

const EMAIL = 'player@example.test';
const PASSWORD = 'correct horse';
const BROKEN_ART = 'a176e286-6309-4652-ab61-afcb7fbfa7de';

async function expectNoHorizontalScroll(page: Page) {
  expect(
    await page.evaluate(
      () => document.documentElement.scrollWidth <= window.innerWidth
    )
  ).toBe(true);
}

test('a signed-out player signs in with email and password', async ({
  page
}) => {
  let signedIn = false;
  const tokens: string[] = [];
  const calls = await mockAccountApi(page, {
    'GET me': () => (signedIn ? { json: LINKED_ME } : SIGNED_OUT),
    'POST login': (body) => {
      tokens.push(body?.turnstile_token ?? '');
      if (body?.password !== PASSWORD) {
        return apiError(401, 'invalid_credentials');
      }
      expect(body).toEqual({
        email: EMAIL,
        password: PASSWORD,
        turnstile_token: expect.stringMatching(/^turnstile-token-\d+$/)
      });
      signedIn = true;
      return { json: { email: EMAIL } };
    },
    'POST logout': () => {
      signedIn = false;
      return { json: { ok: true } };
    },
    'GET runs': () => ({ json: { runs: [] } })
  });

  await page.goto('/account?lang=en');
  await expect(page).toHaveURL(/\/login\?lang=en$/);
  await expect(
    page.getByRole('link', { name: 'Create account' })
  ).toHaveAttribute('href', '/register?lang=en');
  await expect(
    page.getByRole('link', { name: 'Forgot password' })
  ).toHaveAttribute('href', '/reset?lang=en');

  await page.getByLabel('Email').fill(EMAIL);
  await page.getByLabel('Password').fill('wrong password');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('alert')).toHaveText(
    'The email or password is incorrect.'
  );

  await expect
    .poll(() => page.evaluate(() => window.turnstileStub.resets))
    .toBe(1);
  expect(
    await page.evaluate(() => ({
      theme: window.turnstileStub.options.theme,
      appearance: window.turnstileStub.options.appearance,
      sitekey: window.turnstileStub.options.sitekey,
      retry: window.turnstileStub.options.retry
    }))
  ).toEqual({
    theme: 'dark',
    appearance: 'interaction-only',
    sitekey: '1x00000000000000000000AA',
    retry: 'never'
  });
  await page.getByLabel('Password').fill(PASSWORD);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page).toHaveURL(/\/records\?lang=en$/);
  expect(tokens).toHaveLength(2);
  expect(new Set(tokens).size).toBe(2);

  await page.goto('/account?lang=en');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(
    'My account'
  );
  await expect(page.getByRole('main')).toContainText(EMAIL);

  const signOut = page
    .getByRole('main')
    .getByRole('button', { name: 'Sign out' });
  const signOutDialog = page.getByRole('dialog', { name: 'Sign out' });
  await signOut.click();
  await signOutDialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(signOut).toBeFocused();
  expect(calls).not.toContain('POST logout');

  await signOut.click();
  await signOutDialog.getByRole('button', { name: 'Sign out' }).click();
  await expect(page).toHaveURL(/\/login\?lang=en$/);
  expect(calls.filter((call) => call.startsWith('POST'))).toEqual([
    'POST login',
    'POST login',
    'POST logout'
  ]);
});

const CHECK_FAILED =
  'Couldn’t load the human check. Check your connection and retry.';

function signInHandlers() {
  let signedIn = false;
  return {
    'GET me': () => (signedIn ? { json: LINKED_ME } : SIGNED_OUT),
    'POST login': () => {
      signedIn = true;
      return { json: { email: EMAIL } };
    },
    'GET runs': () => ({ json: { runs: [] } })
  };
}

async function fillSignIn(page: Page) {
  await page.getByLabel('Email').fill(EMAIL);
  await page.getByLabel('Password').fill(PASSWORD);
}

test('the human check offers a retry when its script fails to load', async ({
  page
}) => {
  await mockAccountApi(page, signInHandlers(), { scriptFailures: 1 });

  await page.goto('/login?lang=en');
  await expect(page.getByRole('alert')).toHaveText(CHECK_FAILED);
  await page.getByRole('button', { name: 'Retry' }).click();
  await expect(page.getByRole('alert')).toHaveCount(0);

  await fillSignIn(page);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page).toHaveURL(/\/records\?lang=en$/);
});

test('a stalled human check times out into a retry', async ({ page }) => {
  await page.clock.install();
  await mockAccountApi(page, signInHandlers(), { scriptHangs: true });

  await page.goto('/login?lang=en');
  await page.clock.runFor(2_000);
  await expect(page.getByRole('status')).toHaveText('Running the human check…');
  await page.clock.runFor(9_000);
  await expect(page.getByRole('alert')).toHaveText(CHECK_FAILED);
  await expect(page.getByRole('button', { name: 'Retry' })).toBeVisible();
});

test('the human check retries a widget error by hand', async ({ page }) => {
  await mockAccountApi(page, signInHandlers(), { widgetErrors: 1 });

  await page.goto('/login?lang=en');
  await expect(page.getByRole('alert')).toHaveText(CHECK_FAILED);
  await page.getByRole('button', { name: 'Retry' }).click();
  await expect(page.getByRole('alert')).toHaveCount(0);
  expect(await page.evaluate(() => window.turnstileStub.resets)).toBe(1);

  await fillSignIn(page);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page).toHaveURL(/\/records\?lang=en$/);
});

test('a sign-in sent before the human check passes waits for it', async ({
  page
}) => {
  const calls = await mockAccountApi(page, signInHandlers(), { hold: true });

  await page.goto('/login?lang=en');
  await fillSignIn(page);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('button', { name: 'Checking…' })).toBeVisible();
  await expect(page.getByRole('status')).toHaveText('Running the human check…');
  expect(calls).not.toContain('POST login');

  await page.evaluate(() => window.turnstileStub.release());
  await expect(page).toHaveURL(/\/records\?lang=en$/);
  expect(calls.filter((call) => call === 'POST login')).toHaveLength(1);
});

test('a new player registers with an emailed code', async ({ page }) => {
  let registered = false;
  await mockAccountApi(page, {
    'POST register/start': (body) => {
      expect(body).toEqual({
        email: EMAIL,
        turnstile_token: expect.stringMatching(/^turnstile-token-\d+$/)
      });
      return { json: { ok: true } };
    },
    'POST register/confirm': (body) => {
      expect(body).toEqual({
        email: EMAIL,
        code: '012345',
        password: PASSWORD
      });
      registered = true;
      return { json: { email: EMAIL } };
    },
    'GET me': () => (registered ? { json: UNLINKED_ME } : SIGNED_OUT)
  });

  await page.goto('/register');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('注册');
  await page.getByLabel('邮箱').fill(EMAIL);
  await page.getByRole('button', { name: '发送验证码' }).click();
  await expect(page.getByRole('status')).toHaveText(
    `如果 ${EMAIL} 还没有注册，验证码已发到这个邮箱，10 分钟内有效。`
  );
  await page.getByLabel('验证码').fill('012345');
  await page.getByLabel('密码', { exact: true }).fill(PASSWORD);
  await page.getByLabel('确认密码').fill('another password');
  await page.getByRole('button', { name: '注册' }).click();
  await expect(page.getByRole('alert')).toHaveText('两次输入的密码不一致。');
  expect(registered).toBe(false);

  await page.getByLabel('确认密码').fill(PASSWORD);
  await page.getByRole('button', { name: '注册' }).click();
  await expect(page).toHaveURL(/\/account$/);
  await expect(page.getByRole('button', { name: '生成绑定码' })).toBeVisible();
});

test('a player resets the password with an emailed code', async ({ page }) => {
  let reset = false;
  await mockAccountApi(page, {
    'POST password/reset/start': (body) => {
      expect(body?.turnstile_token).toMatch(/^turnstile-token-\d+$/);
      return { json: { ok: true } };
    },
    'POST password/reset/confirm': (body) => {
      if (body?.code !== '654321') {
        return apiError(400, 'invalid_verification_code');
      }
      expect(body).toEqual({
        email: EMAIL,
        code: '654321',
        password: PASSWORD
      });
      reset = true;
      return { json: { email: EMAIL } };
    },
    'GET me': () => (reset ? { json: LINKED_ME } : SIGNED_OUT),
    'GET runs': () => ({ json: { runs: [] } })
  });

  await page.goto('/reset?lang=en');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(
    'Reset password'
  );
  await page.getByLabel('Email').fill(EMAIL);
  await page.getByRole('button', { name: 'Send code' }).click();
  await page.getByLabel('Verification code').fill('000000');
  await page.getByLabel('New password').fill(PASSWORD);
  await page.getByLabel('Confirm password').fill(PASSWORD);
  await page.getByRole('button', { name: 'Save new password' }).click();
  await expect(page.getByRole('alert')).toHaveText(
    'The code is incorrect or expired.'
  );
  await page.getByLabel('Verification code').fill('654321');
  await page.getByRole('button', { name: 'Save new password' }).click();
  await expect(page).toHaveURL(/\/records\?lang=en$/);
});

test('an unlinked profile generates a bind code that links in the game', async ({
  page,
  context
}) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  let me: unknown = UNLINKED_ME;
  let codes = 0;
  await mockAccountApi(page, {
    'GET me': () => ({ json: me }),
    'POST bind-code': () => {
      codes += 1;
      return {
        json: { code: 'K7MQ2XPA', expires_at_ms: Date.now() + 10 * 60_000 }
      };
    }
  });

  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/account');
  await expect(page.getByRole('main')).toContainText(
    '在游戏中打开「对局历史」，进入「BPP 账号」并输入绑定码。'
  );
  await page.getByRole('button', { name: '生成绑定码' }).click();
  await expect(page.getByRole('status', { name: '绑定码' })).toHaveText(
    'K7MQ-2XPA'
  );
  await expect(page.getByRole('timer')).toHaveText(/^(10:00|9:5\d) 后过期$/);
  await page.getByRole('button', { name: '复制' }).click();
  await expect(page.getByRole('button', { name: '已复制' })).toBeVisible();
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(
    'K7MQ2XPA'
  );
  await expectNoHorizontalScroll(page);
  await page.screenshot({
    path: test.info().outputPath('account-bind-code-390.png'),
    fullPage: true
  });
  expect(codes).toBe(1);

  const checkBinding = page.getByRole('button', { name: '检查绑定状态' });
  await checkBinding.click();
  await expect(
    page.getByText('暂未检测到绑定。请在游戏里提交绑定码后再检查。')
  ).toBeVisible();

  me = LINKED_ME;
  await checkBinding.click();
  await expect(page.getByRole('main')).toContainText('SamplePlayer');
});

test('a linked profile links to its records, unlinks after confirming and deletes the account', async ({
  page
}) => {
  let me: unknown = LINKED_ME;
  const calls = await mockAccountApi(page, {
    'GET me': () => ({ json: me }),
    'POST unlink': () => {
      me = UNLINKED_ME;
      return { json: { ok: true } };
    },
    'POST account/delete': (body) =>
      body?.password === PASSWORD
        ? { json: { ok: true } }
        : apiError(401, 'invalid_credentials')
  });

  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto('/account');
  const main = page.getByRole('main');
  await expect(main).toContainText('SamplePlayer');
  await expect(main).toContainText('绑定于 2026年11月18日');
  const backToRecords = main.getByRole('link', { name: '返回我的战绩' });
  await expect(backToRecords).toHaveAttribute('href', '/records');
  await expect(backToRecords).toHaveClass(/bpp-btn-primary/);
  await expect(main.getByRole('button', { name: '退出登录' })).toHaveClass(
    /bpp-btn-ghost/
  );
  await expect(main.getByRole('button', { name: '删除账号' })).toHaveClass(
    /bpp-btn-ghost/
  );
  await page.screenshot({
    path: test.info().outputPath('account-1280.png'),
    fullPage: true
  });

  await page.setViewportSize({ width: 390, height: 844 });
  await expectNoHorizontalScroll(page);
  await page.screenshot({
    path: test.info().outputPath('account-390.png'),
    fullPage: true
  });

  await page.getByRole('button', { name: '解绑' }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog).toContainText('网站不再显示这个游戏账号的战绩');
  await dialog.getByRole('button', { name: '取消' }).click();
  expect(calls).not.toContain('POST unlink');
  await page.getByRole('button', { name: '解绑' }).click();
  await dialog.getByRole('button', { name: '解绑' }).click();
  await expect(page.getByRole('button', { name: '生成绑定码' })).toBeVisible();
  await expect(backToRecords).toHaveCount(0);

  await page.getByRole('button', { name: '删除账号' }).click();
  await expect(dialog.getByRole('button', { name: '删除账号' })).toBeDisabled();
  await dialog.getByLabel('密码').fill('wrong password');
  await dialog.getByRole('button', { name: '删除账号' }).click();
  await expect(dialog.getByRole('alert')).toHaveText('邮箱或密码不正确。');
  await dialog.getByLabel('密码').fill(PASSWORD);
  await dialog.getByRole('button', { name: '删除账号' }).click();
  await expect(page).toHaveURL(/\/login$/);
});

test('Records resets to All heroes when a refetch drops the selected hero', async ({
  page
}) => {
  const vanessa = runSummary({
    run_id: 'vanessa',
    hero: 'Vanessa',
    victories: 3
  });
  const mak = runSummary({ run_id: 'mak', hero: 'Mak', victories: 10 });
  let runs = [vanessa, mak];
  await mockAccountApi(page, {
    'GET me': () => ({ json: LINKED_ME }),
    'GET runs': () => ({ json: { runs } }),
    'GET reviews/achievements': () => ({ json: {} })
  });
  await page.goto('/records?lang=en');
  const hero = page.getByRole('combobox', { name: 'Hero' });
  const history = page.getByRole('region', { name: 'Run history' });
  const totals = page.locator('main dl dd');
  await hero.selectOption('Vanessa');
  await expect(hero).toHaveValue('Vanessa');
  await expect(history.getByRole('listitem')).toHaveText([/Vanessa/]);
  await expect(page.getByRole('img', { name: /^Rating over/ })).toBeVisible();

  runs = [mak];
  await page.context().setOffline(true);
  await page.context().setOffline(false);
  await expect(hero.getByRole('option')).toHaveText(['All heroes', 'Mak']);
  await expect(hero).toHaveValue('');
  await expect(totals).toHaveText(['1', '10.0', '1', '+18']);
  await expect(
    page.getByRole('img', { name: /^Season peak over/ })
  ).toBeVisible();
  await expect(history.getByRole('listitem')).toHaveText([/Mak/]);

  // A new Vanessa run should not silently reapply the expired filter.
  runs = [mak, { ...vanessa, run_id: 'new-vanessa' }];
  await page.context().setOffline(true);
  await page.context().setOffline(false);
  await expect(history.getByRole('listitem')).toHaveCount(2);
  await expect(hero).toHaveValue('');
});

test('the records page sums the last 8 days, groups Runs by day and opens one', async ({
  page
}) => {
  await mockAccountApi(page, {
    'GET me': () => ({ json: LINKED_ME }),
    'GET runs': () => ({ json: { runs: sampleRecords() } }),
    'GET reviews/achievements': () => ({
      json: {
        totalReviewed: 42,
        titles: { god_hand_master: 8 },
        badges: { comeback_king: 6 }
      }
    }),
    ...runDetailHandlers()
  });
  await mockCardArt(page, SAMPLE_TEMPLATE_IDS);

  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto('/records?lang=en');
  const main = page.getByRole('main');
  await expect(main).toContainText('Ranked runs of the last 8 days');
  const totals = main.locator('dl').first();
  await expect(totals.locator('dt')).toHaveText([
    'Runs',
    'Avg wins',
    '10 wins',
    'Rating change'
  ]);
  await expect(totals.locator('dd')).toHaveText(['6', '6.2', '2', '+27']);
  await expect(
    page.getByRole('img', {
      name: 'Season peak over 6 runs in the last 8 days'
    })
  ).toBeVisible();
  await expect(main).toContainText('1,250');
  const heroRows = main.getByRole('row');
  await expect(heroRows).toHaveCount(4);
  const currentRating = heroRows.nth(1).getByRole('cell').last();
  await expect(currentRating).toHaveText('1,218');
  await expect(currentRating).toBeInViewport({ ratio: 1 });
  await expect(heroRows.nth(1)).toContainText(/Stelle\s*3\s*7\.0\s*1/);
  await expect(heroRows.nth(3)).toContainText(/The Dragons\s*1\s*10\.0\s*1/);

  const history = main.getByRole('region', { name: 'Run history' });
  const days = history.getByRole('heading', { level: 3 });
  await expect(days).toHaveCount(3);
  await expect(days.nth(0)).toHaveText('Today');
  await expect(days.nth(1)).toHaveText('Yesterday');
  const rows = history.getByRole('listitem');
  await expect(rows).toHaveCount(6);
  await expect(rows.first().locator('.bpp-hero-badge-mark svg')).toBeVisible();
  await expect(rows.first().locator('.bpp-hero-badge-dot')).toHaveCount(0);
  await expect(rows.first().locator('.bpp-outcome svg')).toBeVisible();
  await expect(rows.nth(0)).toContainText('Diamond victory');
  await expect(rows.first().locator('.bpp-rank-badge')).toContainText('1218');
  await expect(rows.first().getByText('+22', { exact: true })).toBeVisible();
  await expect(rows.nth(2)).toContainText('7 W');
  await expect(rows.nth(2)).toContainText('5 L');
  await expect(rows.nth(3)).toContainText('Gold victory');
  const hero = main.getByRole('combobox', { name: 'Hero' });
  await hero.selectOption('Vanessa');
  await expect(rows).toHaveCount(2);
  await expect(totals.locator('dd').first()).toHaveText('2');
  await expect(
    main.getByRole('img', { name: 'Rating over 2 runs in the last 8 days' })
  ).toBeVisible();
  await expect(main.getByText('Peak 1,250')).toBeVisible();
  await expect(
    main.locator('strong').filter({ hasText: '1,196' })
  ).toBeVisible();
  await hero.selectOption({ label: 'All heroes' });
  await expect(rows).toHaveCount(6);
  await page.screenshot({
    path: test.info().outputPath('records-1280.png'),
    fullPage: true
  });
  await page.setViewportSize({ width: 390, height: 844 });
  await expectNoHorizontalScroll(page);
  const heroPerformance = main.getByRole('button', {
    name: 'Hero performance'
  });
  await expect(heroPerformance).toHaveAttribute('aria-expanded', 'false');
  await heroPerformance.click();
  await expect(main.getByRole('table')).toBeVisible();
  await heroPerformance.click();
  await page.screenshot({
    path: test.info().outputPath('records-390.png'),
    fullPage: true
  });
  await expect(page.getByRole('link', { name: 'My account' })).toHaveAttribute(
    'href',
    '/account?lang=en'
  );

  // View all opens the achievements tab, which keeps lifetime counts.
  await main.getByRole('button', { name: 'View all' }).click();
  await expect(main.getByRole('radio', { name: 'Achievements' })).toBeChecked();
  await expect(main).toContainText(
    'Titles and badges stay after their runs expire'
  );
  await expect(main.locator('.bpp-review-catalog-progress')).toHaveText(
    '2 of 21 earned'
  );
  await expect(main).toContainText('Runs reviewed: 42');
  await expect(main.locator('.bpp-review-catalog-item')).toHaveCount(27);
  await expectNoHorizontalScroll(page);
  await page.setViewportSize({ width: 1280, height: 900 });
  await main.getByText('Runs', { exact: true }).click();
  await expect(history).toBeVisible();

  await rows.first().getByRole('link').click();
  await expect(page).toHaveURL(
    new RegExp(`/records/${SAMPLE_RUN_ID}\\?lang=en$`)
  );
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Stelle');
  await expect(page.getByText('1218 (+18)')).toHaveAttribute(
    'title',
    'Season peak 1250'
  );
  await expect(
    page.getByRole('navigation').first().locator('[aria-current="page"]')
  ).toHaveText('My records');
});

test('the records page sends an unlinked player to link, and says when 8 days hold no Runs', async ({
  page
}) => {
  let me: unknown = UNLINKED_ME;
  await mockAccountApi(page, {
    'GET me': () => ({ json: me }),
    'GET runs': () => ({ json: { runs: [] } })
  });
  await page.goto('/records');
  const main = page.getByRole('main');
  await expect(main).toContainText(
    '绑定游戏账号后，这里显示最近 8 天的排位战绩、复盘与永久称号成就。'
  );
  await expect(main.getByRole('link', { name: '去绑定' })).toHaveAttribute(
    'href',
    '/account'
  );

  await expect(main.getByRole('radiogroup')).toHaveCount(0);

  me = LINKED_ME;
  await page.reload();
  await expect(main).toContainText('最近 8 天没有排位对局。');
  await expect(main.getByRole('link', { name: '去绑定' })).toHaveCount(0);
  // Achievements outlive the 8 days, so the tab stays without Runs.
  await main.getByText('称号与成就', { exact: true }).click();
  await expect(main.locator('.bpp-review-catalog-item')).toHaveCount(27);
});

test('a Run detail decodes the stored Run into a decision timeline', async ({
  page
}) => {
  await mockAccountApi(page, runDetailHandlers());
  await mockCardArt(page, SAMPLE_TEMPLATE_IDS, BROKEN_ART);

  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto(`/records/${SAMPLE_RUN_ID}`);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('斯黛拉');
  await expect(page.getByRole('main')).toContainText('白银胜利');
  await expect(page.getByRole('main')).toContainText('8 胜 3 负');

  const steps = page.getByRole('main').locator('ol > li');
  await expect(steps).toHaveCount(7);
  await expect(page.getByText('当天决策')).toHaveCount(0);
  await expect(steps.nth(0)).toContainText('第 1 天');
  await expect(steps.nth(0)).toContainText('皮格马利翁');
  await expect(steps.nth(0)).toContainText('负');
  await expect(steps.nth(0).locator('dl')).toHaveCount(0);

  await expect(steps.nth(1)).toContainText('PvE');
  await expect(steps.nth(1)).toContainText('未记录阵容');
  await expect(steps.nth(1).locator('dl')).toHaveText('+ 新增Keen Eye');

  await expect(steps.nth(2).locator('dl')).toHaveText(
    [
      '+ 新增Flute · Saxophone',
      '↑ 升级Bangles 青铜→白银 · Trumpet 青铜→白银',
      '− 离场Microphone'
    ].join('')
  );
  await expect(steps.nth(3)).toContainText('第 4 天');
  await expect(steps.nth(3)).toContainText('PvE');
  await expect(steps.nth(3)).toContainText('enc-tide-turner');
  await expect(steps.nth(3)).not.toContainText('未记录阵容');
  await expect(steps.nth(4).locator('dl')).toContainText(
    '− 离场Flute · Saxophone · Bangles · Trumpet · Tambourine'
  );
  await expect(steps.nth(5).locator('dl')).toContainText('Bass 白银→钻石');

  const board = steps.nth(0);
  await expect(board.getByRole('img', { name: 'ISO-Belle' })).toHaveAttribute(
    'src',
    /^https:\/\/cdn\.bazaarplusplus\.com\/card-art\/\d{20}\.webp$/
  );
  await expect(board.getByLabel(/^Socket/)).toHaveCount(0);
  await expect(board.getByRole('img', { name: 'Microphone' })).toHaveCount(0);
  await expect(board.getByLabel('Microphone · 青铜')).toHaveText(
    'Microphone青铜'
  );

  await page.screenshot({
    path: test.info().outputPath('run-detail-1280.png'),
    fullPage: true
  });
  await page.setViewportSize({ width: 390, height: 844 });
  await expectNoHorizontalScroll(page);
  await page.screenshot({
    path: test.info().outputPath('run-detail-390.png'),
    fullPage: true
  });
});

test('a Run with an encounter review shows its title, key moments and hourly choices', async ({
  page
}) => {
  const calls = await mockAccountApi(page, {
    ...runDetailHandlers(),
    [`GET runs/${SAMPLE_RUN_ID}/review`]: () => ({ json: sampleRunReview() })
  });
  await mockCardArt(page, [REVIEW_CRAB_ID, 'start-a'], undefined, {
    [REVIEW_CRAB_ID]: 'Coconut Crab',
    'start-a': 'Bazaar Gate',
    'event-b': 'Strange Mushroom'
  });

  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto(`/records/${SAMPLE_RUN_ID}?lang=en`);
  const main = page.getByRole('main');
  await expect(
    page.getByRole('heading', { name: 'Encounter review' })
  ).toBeVisible();
  expect(calls).toContain(`GET runs/${SAMPLE_RUN_ID}/review`);
  await expect(main).toContainText('Mastermind');
  await expect(main).toContainText('AI 1st match');
  await expect(main).toContainText('2 / 5');
  await expect(main).toContainText('40% · Top 2 100%');

  const badge = page.getByRole('button', { name: 'Comeback king' });
  await badge.click();
  await expect(main).toContainText(
    'Won 10 after losing at least 3 of the first 4 days'
  );

  const days = page.getByRole('group', { name: 'Day navigation' });
  await expect(days.getByRole('button')).toHaveText([
    'Day 1',
    'Day 2',
    'Day 3'
  ]);
  await expect(days.getByRole('button', { pressed: true })).toHaveText('Day 1');
  const choices = page.locator('.bpp-review-choice');
  await expect(choices).toHaveCount(3);
  await expect(choices.nth(0)).toContainText('Hour 1');
  await expect(choices.nth(0)).toContainText('Bazaar Gate');
  await expect(choices.nth(0)).toContainText('Picked AI 1st');
  await expect(choices.nth(1)).toContainText('Coconut Crab');
  await expect(choices.nth(1)).toContainText(REVIEW_UNKNOWN_ID.slice(0, 8));
  await expect(choices.nth(1)).toContainText('About 50% to win');
  await expect(choices.nth(1)).toContainText('Picked AI 2nd');
  await expect(choices.nth(1)).toContainText('Win');

  await page
    .getByRole('radiogroup', { name: 'Filter choices' })
    .getByText('Monsters', { exact: true })
    .click();
  await expect(choices).toHaveCount(1);
  await page
    .getByRole('button', { name: /Day 3 · Hour 2.*Strange Mushroom/ })
    .click();
  await expect(page.getByRole('radio', { name: 'All' })).toBeChecked();
  await expect(days.getByRole('button', { pressed: true })).toHaveText('Day 3');
  await expect(choices).toHaveCount(2);
  await expect(choices.nth(0)).toBeFocused();
  await expect(choices.nth(0)).toBeInViewport();
  await expect(choices.nth(0)).toContainText('Brilliant');

  await page.screenshot({
    path: test.info().outputPath('run-review-1280.png'),
    fullPage: true
  });
  await page.setViewportSize({ width: 390, height: 844 });
  await expectNoHorizontalScroll(page);
  await page.screenshot({
    path: test.info().outputPath('run-review-390.png'),
    fullPage: true
  });
});

test('a review marks the 2nd pick and its share dialog mints a share id once', async ({
  page
}) => {
  let mints = 0;
  await mockAccountApi(page, {
    ...runDetailHandlers(),
    [`GET runs/${SAMPLE_RUN_ID}/review`]: () => ({
      json: sampleRunReview()
    }),
    [`POST runs/${SAMPLE_RUN_ID}/review/share`]: () => {
      mints += 1;
      return {
        json: { shareId: SHARE_ID, expiresAtMs: Date.UTC(2026, 11, 20) }
      };
    }
  });
  await mockCardArt(page, [REVIEW_CRAB_ID, 'start-a'], undefined, {
    [REVIEW_CRAB_ID]: 'Coconut Crab',
    'start-a': 'Bazaar Gate'
  });

  // Missing icons answer as the SPA does: index.html with status 200.
  const icon = readFileSync(
    resolve(
      import.meta.dirname,
      '../public/review-icons/badges/comeback_king.png'
    )
  );
  await page.route('**/review-icons/**', (route) =>
    route.request().url().endsWith('/badges/comeback_king.png')
      ? route.fulfill({ contentType: 'image/png', body: icon })
      : route.fulfill({ contentType: 'text/html', body: '<!doctype html>' })
  );

  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto(`/records/${SAMPLE_RUN_ID}?lang=en`);
  const main = page.getByRole('main');
  await expect(main.locator('.bpp-review-score')).toContainText('2 / 5');
  await expect(main).toContainText('40% · Top 2 100%');
  const choices = page.locator('.bpp-review-choice');
  await expect(choices.nth(0)).toContainText('Picked AI 1st');
  await expect(choices.nth(0)).toContainText('AI 2nd pick');
  await page
    .getByRole('group', { name: 'Day navigation' })
    .getByRole('button', { name: 'Day 2' })
    .click();
  await expect(choices.nth(0)).toContainText('Picked AI 2nd');
  // One badge icon decodes; every other icon is missing and keeps its fallback.
  const badges = page.locator('.bpp-review-badge');
  await expect(
    badges.nth(0).locator('.bpp-review-icon[data-state="loaded"] img')
  ).toBeVisible();
  await expect(badges.nth(0).locator('.bpp-review-badge-dot')).toHaveCount(0);
  await expect(badges.nth(1).locator('.bpp-review-badge-dot')).toBeVisible();
  await expect(badges.nth(1).locator('img')).toHaveCount(0);
  await expect(
    page.locator('.bpp-review-icon[data-kind="titles"]')
  ).toHaveCount(0);

  await page.getByRole('button', { name: 'Share review' }).click();
  const dialog = page.getByRole('dialog', { name: 'Share review' });
  await expect(dialog).toBeVisible();
  await expect(
    dialog.getByRole('img', { name: 'Share image preview' })
  ).toBeVisible();
  await expect(dialog).toContainText(`ID: ${SHARE_ID}`);
  const download = page.waitForEvent('download');
  await dialog.getByRole('link', { name: 'Save PNG' }).click();
  expect((await download).suggestedFilename()).toBe(
    `bpp-review-${SHARE_ID}.png`
  );
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(
    page.getByRole('button', { name: 'Share review' })
  ).toBeFocused();

  await page.getByRole('button', { name: 'Share review' }).click();
  await expect(
    dialog.getByRole('img', { name: 'Share image preview' })
  ).toBeVisible();
  expect(mints).toBe(1);

  await page.setViewportSize({ width: 390, height: 844 });
  await expectNoHorizontalScroll(page);
  await page.screenshot({
    path: test.info().outputPath('run-review-share-390.png')
  });
});

test('a shared review opens without sign-in and an expired one says so', async ({
  page
}) => {
  const calls = await mockAccountApi(page, {
    [`GET reviews/shared/${SHARE_ID}`]: () => ({ json: sampleSharedReview() })
  });
  await mockCardArt(page, [REVIEW_CRAB_ID], undefined, {
    [REVIEW_CRAB_ID]: 'Coconut Crab'
  });

  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(`/r/${SHARE_ID}?lang=en`);
  const main = page.getByRole('main');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Jules');
  await expect(main).toContainText('10–2');
  await expect(main).toContainText('Day 12');
  await expect(main).toContainText(`ID: ${SHARE_ID}`);
  await expect(
    page.getByRole('heading', { name: 'Encounter review' })
  ).toBeVisible();
  await expect(main.locator('.bpp-review-score')).toContainText('2 / 5');
  await expect(main).toContainText('40% · Top 2 100%');
  expect(calls).not.toContain('GET me');
  await expectNoHorizontalScroll(page);

  await page.getByRole('button', { name: 'Share review' }).click();
  const dialog = page.getByRole('dialog', { name: 'Share review' });
  await expect(
    dialog.getByRole('img', { name: 'Share image preview' })
  ).toBeVisible();
  await expect(dialog.getByRole('button', { name: 'Copy link' })).toBeVisible();
  await expectNoHorizontalScroll(page);
  await page.screenshot({
    path: test.info().outputPath('shared-review-dialog-390.png')
  });
  await page.keyboard.press('Escape');
  expect(calls.filter((call) => call.startsWith('POST'))).toEqual([]);

  await page.goto('/r/Missing0001?lang=en');
  await expect(main).toContainText(
    'This shared review link was not found or has expired.'
  );
});

test('a Run with a Run Message Stream groups shops, choices and fights inside its days', async ({
  page
}) => {
  test.slow();
  await mockAccountApi(page, streamRunHandlers());
  // The index names the first shop; the Run's own Battles name the cards it fought with.
  await mockCardArt(page, [], undefined, {
    '705c0d8e-8513-49ce-82e8-81782cdac316': 'Ande'
  });

  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto(`/records/${STREAM_RUN_ID}?lang=en`);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Vanessa');
  const main = page.getByRole('main');
  const decisions = main.locator('.bpp-replay');
  await expect(
    main.getByRole('heading', { name: 'Run replay', level: 2 })
  ).toBeVisible();
  await expect(main.locator('li.bpp-day-card')).toHaveCount(0);
  const dayTabs = decisions.locator('.bpp-day-tabs');
  await expect(
    dayTabs.getByRole('button', { name: /^Day 1\b/ })
  ).toHaveAttribute('aria-current', 'true');
  await expect(
    decisions.locator('.bpp-day-summary').getByText('Win', { exact: true })
  ).toBeVisible();
  const shop = decisions
    .locator('.bpp-replay-hour')
    .filter({ has: page.getByRole('heading', { name: 'Hour 1', exact: true }) })
    .locator('.bpp-visit')
    .filter({ hasText: 'Visited Ande' })
    .first();
  await shop.getByRole('button', { name: /^Visited Ande/ }).click();
  await expect(page.getByRole('dialog', { name: 'Ande' })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(shop).toContainText('Bought');
  const shrimpArt = shop
    .locator('.bpp-decision-card')
    .getByRole('button', { name: /Mantis Shrimp/ })
    .locator('.bpp-card-face');
  await expect(shrimpArt.locator('..')).toHaveAttribute('data-size', '1');
  await expect(shrimpArt.locator('..')).toHaveAttribute(
    'data-name-layout',
    'beside'
  );
  const ratio = await shrimpArt.evaluate((el) => {
    const { width, height } = el.getBoundingClientRect();
    return width / height;
  });
  expect(ratio).toBe(0.5);
  await shop
    .locator('.bpp-decision-card')
    .getByRole('button', { name: /Mantis Shrimp/ })
    .click();
  await expect(
    page.getByRole('dialog', { name: 'Mantis Shrimp' })
  ).toBeVisible();
  await page.keyboard.press('Escape');
  const rerolled = shop
    .locator('.bpp-decision-row')
    .filter({ hasText: 'Rerolled' });
  await expect(rerolled).toHaveCount(1);
  await expect(
    rerolled.locator('[title="Cost 2 gold"] .bpp-run-stat-value')
  ).toHaveText('2');
  await expect(shop).toContainText('Net −6 gold');
  await expect(
    shop.locator('.bpp-decision-row').filter({ hasText: 'Chose' }).first()
  ).toContainText('Ande');
  await expect(
    decisions
      .locator('.bpp-hour-visits > li')
      .filter({ hasText: 'Flute' })
      .filter({ hasText: 'Chose' })
      .first()
  ).toBeVisible();
  await expect(
    decisions.locator('.bpp-visit[data-kind="pvp"]').first()
  ).toContainText('Win');
  await dayTabs.getByRole('button', { name: /^Day 3\b/ }).click();
  const upgrade = decisions
    .locator('.bpp-decision-row')
    .filter({ hasText: 'Zoarcid' })
    .filter({ hasText: 'Upgraded' })
    .first()
    .locator('.bpp-decision-upgrade');
  await expect(upgrade).toHaveText('Silver');
  await expect(upgrade.locator('[data-icon="tier-upgrade"]')).toBeVisible();
  await dayTabs.getByRole('button', { name: /^Day 1\b/ }).click();
  await expect(
    page.getByRole('button', { name: 'Export stream (.json)' })
  ).toHaveCount(0);
  await main.getByText('Raw frames', { exact: true }).click();
  await main.getByLabel('Frame sequence').selectOption('7');
  await expect(main.locator('pre')).toContainText('"RespondsToSeq": 6');
  await expect(
    main.getByRole('button', { name: 'Download frame (.bin)' })
  ).toBeVisible();
  await main.getByText('Raw frames', { exact: true }).click();
  const bought = shop.getByRole('button', {
    name: 'Bought · Mantis Shrimp',
    exact: true
  });
  await bought.click();
  const panel = decisions.locator('.bpp-moment');
  await expect(panel.locator('.bpp-moment-title')).toHaveAccessibleName(
    'Day 1 · Hour 1 · Bought · Mantis Shrimp'
  );
  await expect(
    panel.getByRole('list', { name: 'Offered choices' })
  ).toHaveCount(0);
  const purchase = bought.locator('..');
  await expect(purchase.locator(':scope > [title="2 gold"]')).toBeVisible();
  const alternatives = decisions
    .locator('.bpp-replay-alternatives')
    .getByRole('list', { name: 'Other options (2)' });
  await expect(alternatives.getByRole('listitem')).toHaveCount(2);
  await expect(alternatives).not.toContainText('Mantis Shrimp');
  await bought.press('ArrowDown');
  await expect(
    shop.getByRole('button', { name: 'Rerolled', exact: true })
  ).toBeFocused();
  await expect(alternatives).toHaveCount(0);
  const rerollResults = decisions
    .locator('.bpp-replay-alternatives')
    .getByRole('list', { name: 'Reroll results' });
  await expect(rerollResults.getByRole('listitem')).toHaveCount(3);
  await expect(rerollResults).toContainText('Flying Fish');
  await page.keyboard.press('ArrowUp');
  await expect(bought).toBeFocused();
  await expect(alternatives.getByRole('listitem')).toHaveCount(2);
  await panel.getByRole('button', { name: 'Next' }).click();
  await bought.click();
  async function checkWidth(width: number) {
    await page.setViewportSize({ width, height: width === 1280 ? 900 : 844 });
    const [box, list] = await Promise.all([
      panel.boundingBox(),
      decisions.locator('.bpp-replay-steps').boundingBox()
    ]);
    if (width === 1280) expect(list!.x).toBeLessThan(box!.x);
    else expect(box!.y).toBeLessThan(list!.y);
    await expectNoHorizontalScroll(page);
    expect(await panel.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(
      true
    );
    await expect(panel.locator('.bpp-board-slot')).toHaveCount(20);
    if (width === 390) {
      const face = panel.locator('.bpp-board .bpp-card-face').first();
      expect(
        await face.evaluate((el) => {
          const label = el
            .querySelector('.bpp-card-fallback')!
            .getBoundingClientRect();
          const tile = el.getBoundingClientRect();
          const board = el.closest('.bpp-board')!.getBoundingClientRect();
          return (
            label.left >= tile.left &&
            label.right <= tile.right &&
            label.top >= tile.top &&
            label.bottom <= tile.bottom &&
            tile.bottom <= board.bottom
          );
        })
      ).toBe(true);
    }
    await bought.evaluate((el) => el.scrollIntoView({ block: 'start' }));
    if (width !== 320)
      await page.screenshot({
        path: test.info().outputPath('moment-' + width + '.png')
      });
  }
  await checkWidth(1280);
  await checkWidth(390);
  await checkWidth(320);
});

test('switching language keeps the selected replay battle on screen', async ({
  page
}) => {
  await mockAccountApi(page, streamRunHandlers());
  await mockCardArt(page, []);
  await page.goto(`/records/${STREAM_RUN_ID}?lang=en`);
  const replay = page.locator('.bpp-replay');
  await replay.getByRole('button', { name: /^Day 3\b/ }).click();
  const moment = replay.locator('.bpp-moment');
  await expect(moment).toHaveAccessibleName(/Jules/);
  const openReplay = await replay.elementHandle();

  await page.getByRole('link', { name: '中', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('凡妮莎');
  // A loading panel would detach the open replay even if it flashed briefly.
  expect(await openReplay.evaluate((el) => el.isConnected)).toBe(true);
  await expect(replay.locator('.bpp-day-tab[aria-current]')).toContainText(
    '第 3 天'
  );
  await expect(moment).toHaveAccessibleName(/朱尔斯/);
});

test('a Run that is gone or never existed is not found', async ({ page }) => {
  await mockAccountApi(page, {});
  await page.goto('/records/missing-run?lang=en');
  await expect(page.getByRole('main')).toContainText(
    'This run wasn’t found. Runs older than 8 days are deleted.'
  );
});

test('after unlinking, a Run viewed before shows only that it is gone', async ({
  page
}) => {
  let linked = true;
  const detail = runDetailHandlers();
  await mockAccountApi(page, {
    'GET me': () => ({ json: linked ? LINKED_ME : UNLINKED_ME }),
    'GET runs': () => ({
      json: { runs: linked ? sampleRecords() : [] }
    }),
    'POST unlink': () => {
      linked = false;
      return { json: { ok: true } };
    },
    [`GET runs/${SAMPLE_RUN_ID}`]: (body, request) =>
      linked
        ? detail[`GET runs/${SAMPLE_RUN_ID}`](body, request)
        : apiError(404, 'not_found'),
    [`GET runs/${SAMPLE_RUN_ID}/payload`]: (body, request) =>
      linked
        ? detail[`GET runs/${SAMPLE_RUN_ID}/payload`](body, request)
        : apiError(404, 'not_found')
  });
  await mockCardArt(page, []);

  await page.goto(`/records/${SAMPLE_RUN_ID}?lang=en`);
  await expect(page.getByRole('main').locator('ol > li')).toHaveCount(7);
  await page.getByRole('link', { name: '← All runs' }).click();
  await page.getByRole('link', { name: 'My account' }).click();
  await page.getByRole('button', { name: 'Unlink' }).click();
  await page
    .getByRole('dialog')
    .getByRole('button', { name: 'Unlink' })
    .click();
  await expect(
    page.getByRole('button', { name: 'Generate bind code' })
  ).toBeVisible();

  await page.goBack();
  await page.goBack();
  await expect(page).toHaveURL(new RegExp(`/records/${SAMPLE_RUN_ID}`));
  await expect(page.getByRole('main')).toContainText('This run wasn’t found.');
  await expect(page.getByRole('heading', { level: 1 })).toHaveCount(0);
  await expect(page.getByRole('main').locator('ol > li')).toHaveCount(0);
});
