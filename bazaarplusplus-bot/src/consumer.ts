import type { AtMessageJob, Env, GroupMembershipJob, Job } from './env';
import {
  type Names,
  DAY,
  HELP,
  heroName,
  UserError,
  parseCommand,
  queryWindow
} from './commands';
import {
  Data,
  isLegacyUuid,
  isSdkAccountId,
  builds,
  cardArt,
  heroes,
  names,
  claimMessage,
  completeMessage,
  releaseMessage,
  recordGroup,
  type CardArt
} from './data';
import { decodeBundle, readBounded } from './bundle';
import type { BundleRef, Run } from './model';
import { accepted, heroBaseline } from './stats';
import {
  heroesOverviewHtml,
  heroesOverviewText,
  heroHtml,
  statsHtml,
  statsText,
  type ReportInput
} from './report';
import { QQClient, QQError } from './qq';
import { releaseMessage as releaseInfo } from './releases';
import type { Browser } from '@cloudflare/puppeteer';
import { closeBrowser, openBrowser, render } from './render';

const MAX_BUNDLES = 60;
const MAX_PAGES = 10;
interface Reply {
  text: string;
  html?: string;
}
type Marks = Record<string, number>;
interface Hooks {
  mark?: (step: string, value?: number) => void;
  image?: () => void;
}
async function reportBundles(
  data: Data,
  player: Awaited<ReturnType<Data['resolve']>>,
  reportFrom: number,
  now: number,
  signal: AbortSignal
) {
  const legacy = isLegacyUuid(player.account_id);
  const cutoff = now - 3 * DAY;
  const sdkIds = new Set<string>();
  const refs = new Map<string, BundleRef>();
  let recent = false;
  let pages = 0;
  async function collect(account: string, from: number) {
    let cursor: Awaited<ReturnType<Data['page']>>['next_after'] = null;
    do {
      signal.throwIfAborted();
      if (++pages > MAX_PAGES)
        throw new UserError('上传记录过多，请缩短查询时间后重试。');
      const page = await data.page(account, from, now, cursor);
      for (const ref of page.items) {
        const uploader = ref.uploader_account_id ?? account;
        if (isSdkAccountId(uploader)) sdkIds.add(uploader);
        if (ref.stored_at_ms >= cutoff) recent = true;
        if (ref.stored_at_ms >= reportFrom && !refs.has(ref.bundle_id))
          refs.set(ref.bundle_id, { ...ref, uploader_account_id: uploader });
      }
      cursor = page.next_after;
    } while (cursor);
  }
  // Short reports still need the full inactivity window before changing a binding.
  await collect(
    player.account_id,
    legacy ? Math.min(reportFrom, cutoff) : reportFrom
  );
  const name = player.display_name;
  let reportName = name.startsWith('account:') ? player.account_id : name;
  if (legacy && sdkIds.size === 1) {
    const [sdkId] = sdkIds;
    const placeholder = name.startsWith('account:') || isLegacyUuid(name);
    if (placeholder) {
      const resolved = await data
        .players({ account_id: sdkId })
        .catch(() => null);
      reportName = resolved?.players?.[0]?.display_name ?? sdkId;
    }
    await data
      .upgradeLegacyBinding(
        player.account_id,
        sdkId,
        placeholder ? reportName : undefined
      )
      .catch(() => {});
  } else if (
    legacy &&
    !sdkIds.size &&
    !recent &&
    name.trim() &&
    !name.startsWith('account:') &&
    !isLegacyUuid(name) &&
    !isSdkAccountId(name)
  ) {
    const found = await data.players({ name }).catch(() => null);
    if (found && !found.has_more) {
      const others = found.players.filter(
        (p) => p.account_id.toLowerCase() !== player.account_id.toLowerCase()
      );
      if (others.length === 1 && isSdkAccountId(others[0].account_id)) {
        const sdk = others[0];
        await collect(sdk.account_id, reportFrom);
        await data
          .upgradeLegacyBinding(
            player.account_id,
            sdk.account_id,
            sdk.display_name
          )
          .catch(() => {});
      }
    }
  }
  const limited = refs.size > MAX_BUNDLES;
  const selected = [...refs.values()]
    .sort(
      (a, b) =>
        a.stored_at_ms - b.stored_at_ms ||
        a.bundle_id.localeCompare(b.bundle_id)
    )
    .slice(-MAX_BUNDLES);
  return { selected, limited, reportName };
}

export async function replyFor(
  job: AtMessageJob,
  env: Env,
  signal: AbortSignal,
  { mark = () => {}, image = () => {} }: Hooks = {}
): Promise<Reply> {
  const translations: Names = await names(signal).catch(() => ({
    heroes: {},
    names: {}
  }));
  mark('names');
  const command = parseCommand(job.content, translations);
  if (command.kind === '帮助') return { text: HELP };
  if (command.kind === '状态' || command.kind === '下载')
    return { text: await releaseInfo(command.kind === '状态', signal) };
  const data = new Data(env, signal);
  if (command.kind === '解绑') return { text: await data.unbind(job.memberId) };
  const now = Date.now();
  const window = queryWindow(
    job.timestamp,
    command.kind === '绑定' ? 7 : command.days
  );
  if (command.kind === '绑定')
    return {
      text: await data.bind(job.memberId, command.name!, window.from, now)
    };
  const art =
    command.kind === '英雄' && !command.hero
      ? Promise.resolve<CardArt>({})
      : cardArt(signal).catch((): CardArt => ({}));
  if (command.kind === '英雄') {
    image();
    const hero = command.hero;
    const [snapshot, corpus] = await Promise.all([
      heroes(signal).catch(() => null),
      hero ? builds(signal).catch(() => null) : null
    ]);
    if (!snapshot) throw new UserError('英雄数据暂时无法读取，请稍后再试。');
    if (!hero)
      return {
        text: heroesOverviewText(snapshot, translations),
        html: heroesOverviewHtml(snapshot, translations)
      };
    const { runs } = heroBaseline(snapshot, hero);
    return {
      text: `${heroName(hero, translations)} · ${snapshot.window.start} 至 ${snapshot.window.end}（UTC）\n完成 ${runs.completed} 局，十胜 ${runs.ten_win} 局`,
      html: heroHtml(hero, snapshot, corpus, translations, await art)
    };
  }
  const player = await data.resolve(job.memberId, command.name);
  mark('resolve');
  image();
  const runs: Run[] = [];
  let downloaded = 0;
  let skipped = 0;
  const { selected, limited, reportName } = await reportBundles(
    data,
    player,
    window.from,
    now,
    signal
  );
  const downloads = new Map<number, Promise<Uint8Array>>();
  const download = (i: number) => {
    const ref = selected[i];
    if (!ref || downloads.has(i)) return;
    const bytes = fetch(ref.download_url, { signal }).then((r) =>
      readBounded(r, 8_388_607)
    );
    // A download left behind by an early exit must not raise an unhandled rejection.
    bytes.catch(() => {});
    downloads.set(i, bytes);
  };
  for (const [i, ref] of selected.entries()) {
    signal.throwIfAborted();
    for (let ahead = i; ahead < i + 4; ahead++) download(ahead);
    const bytes = await downloads.get(i)!;
    downloads.delete(i);
    downloaded++;
    let run: Run;
    try {
      run = await decodeBundle(
        bytes,
        ref,
        ref.uploader_account_id ?? player.account_id
      );
    } catch {
      skipped++;
      continue;
    }
    if (
      !accepted(run) ||
      run.ended === null ||
      run.ended < window.from ||
      run.ended >= window.before
    )
      continue;
    runs.push(run);
  }
  mark('bundles');
  mark('count', downloaded);
  runs.sort((a, b) => a.ended! - b.ended! || a.id.localeCompare(b.id));
  if (!runs.length)
    throw new UserError(
      skipped
        ? `有 ${skipped} 份 Bundle 无法读取，暂时无法生成战绩。`
        : '这段时间没有符合条件的已上传完成局。刚结束的对局请等上传完成后再查。'
    );
  const input: ReportInput = {
    name: reportName,
    runs,
    from: window.from,
    before: window.before,
    names: translations,
    art: await art,
    limit: limited ? MAX_BUNDLES : undefined,
    skipped
  };
  return { text: statsText(input), html: statsHtml(input) };
}
function isGroupMembershipJob(job: Job): job is GroupMembershipJob {
  return job.kind === 'group_add' || job.kind === 'group_del';
}
export async function handleJob(job: Job, env: Env): Promise<void> {
  if (isGroupMembershipJob(job)) {
    await recordGroup(
      env.DB,
      job.groupId,
      job.kind === 'group_add',
      job.timestamp
    );
    return;
  }
  const remaining = job.timestamp + 280_000 - Date.now();
  if (remaining <= 0) return;
  if (!(await claimMessage(env.DB, job.messageId, Date.now()))) {
    console.log(JSON.stringify({ event: 'bot.duplicate_dropped' }));
    return;
  }
  try {
    await deliverMessage(
      job,
      env,
      AbortSignal.timeout(Math.min(240_000, remaining))
    );
  } catch (error) {
    await releaseMessage(env.DB, job.messageId).catch(() => {});
    throw error;
  }
  // A failed bookkeeping write after sending must not trigger another reply.
  await completeMessage(env.DB, job.messageId, Date.now()).catch(() => {});
}

async function deliverMessage(
  job: AtMessageJob,
  env: Env,
  signal: AbortSignal
): Promise<void> {
  await recordGroup(env.DB, job.groupId, true, job.timestamp).catch(() => {});
  const qq = new QQClient(env, signal);
  const started = Date.now();
  const marks: Marks = { queued: started - job.timestamp };
  const mark = (step: string, value = Date.now() - started) => {
    marks[step] = value;
  };
  const log = (outcome: string) =>
    console.log(
      JSON.stringify({
        event: 'bot.timing',
        outcome,
        ...marks,
        total: Date.now() - started
      })
    );
  const session: { browser?: Promise<Browser> } = {};
  const image = () => {
    session.browser = openBrowser(env.BROWSER);
    // Render awaits this same promise so an early rejection still reaches the fallback.
    session.browser.then(
      () => mark('launch'),
      () => {}
    );
  };
  try {
    let reply: Reply;
    try {
      reply = await replyFor(job, env, signal, { mark, image });
    } catch (error) {
      if (!(error instanceof UserError))
        console.error(
          JSON.stringify({
            event: 'bot.query_failed',
            error: error instanceof Error ? error.name : 'Unknown'
          })
        );
      reply = {
        text:
          error instanceof UserError
            ? error.message
            : '查询暂时失败，请稍后再试。'
      };
    }
    if (reply.html && !signal.aborted) {
      try {
        const shot = await render(
          reply.html,
          (session.browser ??= openBrowser(env.BROWSER)),
          mark,
          signal
        );
        mark('render');
        mark('bytes', shot.length);
        await qq.image(job, shot);
        mark('upload');
        log('image');
        return;
      } catch (error) {
        if (error instanceof QQError && error.code === 40054005) return;
        console.error(
          JSON.stringify({
            event: 'bot.image_failed',
            code: error instanceof QQError ? error.code : null
          })
        );
      }
    }
    // Leave time for a text fallback even when calculating the image timed out.
    if (Date.now() >= job.timestamp + 290_000) return;
    const fallback = new QQClient(env, AbortSignal.timeout(8_000));
    try {
      await fallback.text(job, reply.text);
      log('text');
    } catch (error) {
      if (!(error instanceof QQError && error.code === 40054005)) throw error;
    }
  } finally {
    if (session.browser) await closeBrowser(session.browser);
  }
}
export default {
  async queue(batch: MessageBatch<Job>, env: Env): Promise<void> {
    for (const message of batch.messages) {
      try {
        await handleJob(message.body, env);
        message.ack();
      } catch (error) {
        console.error(
          JSON.stringify({
            event: 'bot.reply_failed',
            code: error instanceof QQError ? error.code : null
          })
        );
        if (Date.now() < message.body.timestamp + 270_000)
          message.retry({ delaySeconds: 5 });
        else message.ack();
      }
    }
  }
};
