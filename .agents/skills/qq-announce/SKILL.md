---
name: qq-announce
description: Post a promoted BazaarPlusPlus release to the QQ groups through the QQ official Bot — the release notes as Markdown, then BPP_Win_<v>.exe, BPP_Mac_<v>.dmg and BPP_Android_<v>.apk. Previews in the test group first, then sends to every release group. Run by hand after promote.
disable-model-invocation: true
argument-hint: [release notes]
---

# Announce a release in the QQ groups

`scripts/announce.ts` does the work; run it from the repository root. It sends through the shared client `scripts/qqbot/client.ts`, which reads the bot's AppID and AppSecret from `config.toml` `[qqbot]`; the `qqbot` profile injects them, so a `--send` run starts with `bun scripts/workspace.ts run qqbot --`. Every message it sends is public at once and cannot be recalled by this skill, so each send waits for the user's yes.

## Shared feed

Edit `release/announcements.json` and preview with `just release::publish-announcements`. Add `--upload` only to publish the validated feed and purge its CDN URL. Publishing does not send QQ messages.

In steps 3–5, replace `--notes <file>` with `--from-announcements [version]` for the tracked Chinese notes (newest by default). The dry run prints the Markdown. Use `--platforms ''` for notes only. Check the version against the selected files before sending.

## Groups

`scripts/qqbot/groups.json` lists the groups by name and `group_openid`:

| Role    | Group                                                               |
| ------- | ------------------------------------------------------------------- |
| test    | BPP Bot 开发测试 (2 members)                                        |
| release | Bazaar++内测, 巴扎加加 2 群, 巴扎加加 3 群, 巴扎加加 4 群, BazaarPlusPlus 安卓测试 |

Each group gets the same messages, in this order: notes, Win, Mac, Android. `heroReport` in the same file names the groups that get the daily report (`.github/workflows/daily-report.yml`).

## Steps

1. **Versions.** Run the dry run (step 3) without `--notes` first: it prints each platform's published version. Desktop and Android can differ; Android may also lag behind. Ask the user which platforms this announcement covers, and leave the others out with `--platforms` (`win`, `mac`, `android`), so the groups do not get an installer they already have.

2. **Notes.** Use `assets/notes-template.md` for both paths. Fill `{version}` with the desktop version, append `（安卓 <v>）` if Android differs, and use today's date (YYYY-MM-DD). Group changes under 新增, 修复 and 改进. Drop empty headings.

   - **User-written bullets.** Preserve the wording. Only place and sort the items. Ask if a category is unclear. Do not add, merge or rewrite anything. Use the supplied headline or remove the quote line.
   - **Agent-drafted notes from commits, PRs or changes.** Write concise Chinese about what players can see, use or feel. Omit dependency bumps, refactors, tests, CI, loader versions and architecture jargon. Only claim outcomes supported by the changes.
     - Limit the entire announcement to 350 characters excluding URLs. Write 3–7 change bullets, each one sentence of at most 30 characters including its prefix. Keep `{highlight}` to one sentence of at most 35 characters or drop the quote line.
     - Leave cross-platform items unprefixed. For a single platform use only `桌面：`, `安卓：` or `iOS：`.

     工程描述 → 玩家公告

     - 升级加载器并裁剪冗余 interop，包体由 66 MB 降至 51 MB → 安卓：安装包减小 15 MB
     - 采用 ASTC 分级、图集去重、关闭移动端 SSAO 并扩充核心 AOT → iOS：高天数战斗减少闪退与掉帧
     - 增量复用本地卡图与附魔缓存，热更无需重解包全部 Unity 资源 → 游戏小更新后，安装器生成卡图更快

   Keep download links from the template. Open the public TestFlight link in Safari. Its slug `3bpgrYy6` is part of the URL, never an 邀请码 or 兑换码. When iOS ships, show its version at most once by changing only the download label to e.g. `iOS TestFlight（6.8.0 · 60902）：`. Never put it in change bullets.

   Done when the Markdown is saved to the scratchpad as `notes-<version>.md` and, for agent drafts, all 3–7 change bullets describe player-visible outcomes in ≤30 characters each and the total is ≤350 characters excluding URLs.

3. **Dry run.** Run without `--send` and show the user the notes and the printed plan:

   ```bash
   bun .agents/skills/qq-announce/scripts/announce.ts --target test --notes <notes file> [--platforms ...]
   ```

   Check that each file's version matches the title of the notes.

4. **Preview in the test group.** After the user's yes, prefix `bun scripts/workspace.ts run qqbot --` and add `--send`. Ask the user to check the test group: the notes render as Markdown and the file names are right. Verify that QQ Bot accepted all Markdown links, including the TestFlight URL.

5. **Release.** After the user says the preview is good, run the dry run with `--target release`, show the plan, and on their yes run it again through `bun scripts/workspace.ts run qqbot --` with `--send`. The script sends to the release groups one after another.

6. **Report** what the script printed: the groups done, or the error and the resume commands.

## Failures

- If the script stops partway, it prints what each group got and the `--groups`, `--platforms` and `--notes` to resume with. Use exactly those, so no group gets a message twice.
- `40034105`: that group has not allowed proactive messages. The group owner must remove the bot, re-add it from mobile QQ, and enable 「设置主动推送消息能力」 under 「设置权限」.
- `40093002`: the daily file upload quota is used up. Resume the next day.
- `40093003` (群文件超过上限): that group's file storage is full. The group owner or an admin deletes old group files in QQ, then resume that group with the printed flags; they leave out `--notes`, because the notes already went out.

## Adding a group

The QQ API has no call that lists the bot's groups, and a QQ group number is not a `group_openid`. Instead, `bazaarplusplus-bot` automatically records every `group_openid` it sees in D1 (`groups` table) whenever the bot is added to a group (`GROUP_ADD_ROBOT`), removed (`GROUP_DEL_ROBOT`), or `@`-mentioned (`GROUP_AT_MESSAGE_CREATE`). Add the bot to the group (with 「接收所有消息」 and 「设置主动推送消息能力」 on) or `@`-mention it once, then run `just bot::groups` to list newly discovered groups with their live QQ name and member count, and add `{ "name", "openid" }` to `scripts/qqbot/groups.json`.
