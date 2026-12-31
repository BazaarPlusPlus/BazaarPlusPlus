# 公开文件收进一个桶、一个域名，私有数据按信任边界分桶

5.x 时代每类公开文件各有一个 R2 桶和一个子域名（安装包、统计快照、支持者名单、台词各一个），V6 开发期间又为换契约版本新建过桶和域名。每多一个桶，token 授权、文档和迁移就多一份。

## 决定

公开文件只放在 `bazaarplusplus-public` 一个桶，只挂 `cdn.bazaarplusplus.com` 一个域名。第一层目录按写入方划分，每条流水线只写自己的前缀：

- `installer/`：发版流程（`release/storage/r2-store.ts`，`RELEASE_BASE_URL`）。
- `metrics/v6/`：analyzer。契约换版本时并排加 `metrics/v7/`，不新建桶或域名。
- `game-status/`：Steam 与 Android 的游戏监视工作流（[ADR 0004](0004-snapshot-lock.md)、[ADR 0016](0016-one-game-compatibility-rule.md)）。
- `mod-data/`：维护者用 `just release::mod-data` 上传的支持者名单、台词和中文名（`release/snapshots/mod-data.ts`）。
- `card-art/`：Card Catalog（[ADR 0020](0020-card-catalog.md)）。

私有数据按"谁能读"分桶，不按用途分：

- `bazaarplusplus-bundle-v6`：玩家 Bundle（`bundles/`，8 天生命周期规则只作用于这个前缀）和 analyzer 状态（`analyzer-state/`）。
- `bazaarplusplus-game-libs`：游戏派生的构建输入。分桶原是为了让 CI 和 Dependabot 的只读 token 读不到玩家数据；2026-10-30（#702）起它们与本机共用一把可读写所有桶的操作员 token（见[开发命令](../development.md#新-clone-与本地配置)），这条边界已不由 token 执行。

游戏本体文件（游戏程序集、官方 APK、`libil2cpp.so`、`global-metadata.dat`）不进公开桶。公开桶里的游戏派生物各有自己的决定：interop 包见 [ADR 0012](0012-android-app.md)，卡图与卡牌文本见 [ADR 0020](0020-card-catalog.md)。

旧桶和旧域名不迁移。6.0.0 提升后，只把它的清单原样写进 5.x 读取的旧安装包桶一次，让 5.x 安装器更新到 6.0.0，之后从新地址更新。随后旧桶、旧域名和 V5 server 停用。

## 否决的方案

- 沿用旧安装包桶当公开桶。省一次复制，但桶名与内容不符，仍要改目录。
- game-libs 并进私有数据桶。桶少一个，但只读 token 会读到玩家截图（#702 改用一把可读写所有桶的 token 后，这条理由已不成立；两个桶保持不变）。
- 按子域名区分内容。每类内容仍要一个域名和一条 DNS 记录。
- 复制全部历史安装包，再用 Cloudflare URL Rewrite 把旧域名改写到新桶。5.x 不需要桥接，但要复制全部历史、长期维护改写规则，6.0.0 也要等迁移完成才能发布。

## 代价

- 5.x 客户端的支持者名单、台词和推荐数据不再更新，也不能再上传或查询 Ghost Battle。
- 6.0.0 之前的安装包不进新桶，官网不再提供下载。
