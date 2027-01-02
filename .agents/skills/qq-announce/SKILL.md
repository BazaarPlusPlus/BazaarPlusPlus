---
name: qq-announce
description: Send a promoted BazaarPlusPlus release to the QQ groups through the QQ official Bot — the published release notes, then the Win, Mac and Android installers. Test group first, then every release group. Run by hand after promote.
disable-model-invocation: true
argument-hint: [version and platforms, e.g. 6.9.7 | 6.9.7 android]
---

# Announce a release in the QQ groups

`scripts/announce.ts` does the work; run it from the root of an up-to-date `master` checkout. A `--send` run starts with `bun scripts/workspace.ts run qqbot --`, which injects the bot's credentials from `config.toml` `[qqbot]`. Every message is public at once and this skill cannot recall it, so each send waits for the user's yes.

The notes come from `release/announcements.json`. `/release-ship` writes and publishes them; if the version has no entry there, do that first ([更新公告](../../../docs/release.md#更新公告)). Do not write a second version of the notes here.

## Groups

`scripts/qqbot/groups.json` lists one test group and the release groups by name and `group_openid`. Each group gets the notes, then Win, Mac and Android. `heroReport` in the same file names the groups that get the daily report (`.github/workflows/daily-report.yml`).

## Steps

1. **Dry run.** Nothing is sent without `--send`:

   ```bash
   bun .agents/skills/qq-announce/scripts/announce.ts --target test --from-announcements <version> [--platforms win,mac,android]
   ```

   It prints the notes, and each installer with its published version. Desktop and Android can differ. Confirm with the user which platforms this announcement covers and leave the others out with `--platforms`, so the groups do not get an installer they already have. `--platforms ''` sends the notes alone.

   Done when the user has seen the notes and the plan, and every installer is one they want sent.

2. **Preview in the test group.** After the user's yes, prefix `bun scripts/workspace.ts run qqbot --` and add `--send`. Ask the user to check the test group: the notes render as Markdown, the file names are right, and every link opens, including TestFlight.

3. **Release.** After the user says the preview is good, run the dry run with `--target release`, show the plan, and on their yes run it again through `bun scripts/workspace.ts run qqbot --` with `--send`. The script sends to the release groups one after another.

4. **Report** what the script printed: the groups done, or the error and the resume commands.

For a message that is not a release, save its Markdown to the scratchpad and pass `--notes <file> --platforms ''` instead of `--from-announcements`. The steps and approvals are the same.

## Failures

- If the script stops partway, it prints what each group got and the flags to resume with. Use exactly those, so no group gets a message twice.
- `40034105`: that group has not allowed proactive messages. The group owner must remove the bot, re-add it from mobile QQ, and enable 「设置主动推送消息能力」 under 「设置权限」.
- `40093002`: the daily file upload quota is used up. Resume the next day.
- `40093003` (群文件超过上限): that group's file storage is full. The group owner or an admin deletes old group files in QQ, then resume that group with the printed flags; they leave out the notes, which already went out.

## Adding a group

The QQ API has no call that lists the bot's groups, and a QQ group number is not a `group_openid`. Instead, `bazaarplusplus-bot` records every `group_openid` it sees in D1 (`groups` table) when the bot is added to a group, removed, or `@`-mentioned. Add the bot to the group (with 「接收所有消息」 and 「设置主动推送消息能力」 on) or `@`-mention it once, then run `just bot::groups` to list newly discovered groups with their live QQ name and member count, and add `{ "name", "openid" }` to `scripts/qqbot/groups.json`.
