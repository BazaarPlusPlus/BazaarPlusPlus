---
superseded-by: 0027-v7-cutover.md
---

# 6.0.0 改用新的 Data Root，mod 不读旧数据

本文记录 V5 到 V6 的切换。7.0.0 的数据目录、首次启动导入和旧版本维护见 [ADR 0027](0027-v7-cutover.md)。

`BazaarPlusPlusV5/` 从 mod 4.7.0 起写入，经过多轮原地迁移，表结构、打开时的修复逻辑和封包资格规则都带着历史包袱。6.0.0 不再原地迁移，改写新的 Data Root `BazaarPlusPlusV6/`。

## 决定

- mod 只认当前 Data Root（`PathConstants.DataRootDirectoryName`）。mod 不读、不写、不检测任何 Legacy Root。`user_version` 从 1 重新计数，[mod ADR 0011](../../bazaarplusplus-mod/docs/adr/0011-schema-version-names-column-shape.md) 的版本规则从 V6 v1 起适用。
- 表结构只有 mod 一个来源：`bazaarplusplus-mod/src/BazaarPlusPlus.Storage/history-database-v6.schema.sql`。installer 用同一个文件建库，不手写 DDL。
- Data Root 的名字由 mod 和 installer（`BAZAAR_DATA_DIRECTORY`）各写一次。`release::check` 校验两者一致（`release/desktop/history-database.ts`）。
- 不会上传的对局用表结构里的显式状态表示（`upload_policy = 'history_only'`），封包资格条件和 installer 清理的保护条件都先判断它。不能靠伪造一条 outbox 记录挡住封包。
- 6.0.0 到 6.1.x 的 installer 把 V5 历史一次性导入为 History-Only Run，6.2.0 删除了导入。导入过的对局仍是 History-Only Run。Legacy Root 的处理归 [installer ADR 0008](../../bazaarplusplus-installer/docs/adr/0008-legacy-data-roots-and-v5-import.md)。
- 大版本切换时，master 直接做新版本。旧版本只留发布标签（`5.7.0`），不接热修、不发版。

## 否决的方案

- 在 V5 目录原地迁移到新表结构。想甩掉的包袱会留在 mod 里。
- mod 首次启动时导入 V5。mod 要长期带着读 V5 的代码，导入失败会影响游戏内功能。
- installer 手写 V6 DDL。表结构会有两个来源。
- 导入 V5 里没上传的对局，并在 V6 继续上传。V6 的上传队列就得兼容 V5 的封包状态。
- 维护 `5.x` 热修线。两条线都要 CI、发版权限和 Snapshot Lock。

## 代价

- V5 期间没上传的对局永久丢失。
- 6.2.0 之后才首次从 5.x 升级的用户不会自动导入。`BazaarPlusPlusV5/` 留在磁盘上作为 Legacy Root，由用户决定是否删除。
