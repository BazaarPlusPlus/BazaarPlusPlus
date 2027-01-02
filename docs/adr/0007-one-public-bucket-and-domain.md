# 公开文件收进一个桶、一个域名，私有数据按信任边界分桶

每类公开文件各用一个 R2 桶和一个子域名时，每多一个桶，token 授权、文档和迁移就多一份。

## 决定

公开文件只放在 `bazaarplusplus-public` 一个桶，只挂 `cdn.bazaarplusplus.com` 一个域名。第一层目录按写入方划分，每条流水线只写自己的前缀：

- `installer/`：发版流程（`release/storage/r2-store.ts`，`RELEASE_BASE_URL`）。
- `metrics/v6/`：analyzer。契约换版本时并排加 `metrics/v7/`，不新建桶或域名。
- `game-status/`：Steam 与 Android 的游戏监视工作流（[ADR 0004](0004-snapshot-lock.md)、[ADR 0016](0016-one-game-compatibility-rule.md)）。
- `mod-data/`：维护者用 `just release::mod-data` 上传的支持者名单、台词和中文名（`release/snapshots/mod-data.ts`）。
- `card-art/`：Card Catalog（[ADR 0020](0020-card-catalog.md)）。

私有数据按"谁能读"分桶，不按用途分：

- `bazaarplusplus-bundle-v6`：玩家 Bundle（`bundles/`，8 天生命周期规则只作用于这个前缀）和 analyzer 状态（`analyzer-state/`）。
- `bazaarplusplus-game-libs`：游戏派生的构建输入。分桶原是为了让 CI 和 Dependabot 的只读 token 读不到玩家数据；现在只取游戏程序集的 CI job 和 Dependabot 用只读的 `CLOUDFLARE_CI_READ_TOKEN`，需要写入的工作流与本机共用可读写所有桶的操作员 token（见[开发命令](../development.md#新-clone-与本地配置)），所以这条边界对后者不由 token 执行。

游戏本体文件（游戏程序集、官方 APK、`libil2cpp.so`、`global-metadata.dat`）不进公开桶。公开桶里的游戏派生物各有自己的决定：interop 包见 [ADR 0012](0012-android-app.md)，卡图与卡牌文本见 [ADR 0020](0020-card-catalog.md)。

## 否决的方案

- game-libs 并进私有数据桶。桶少一个，但只读 token 会读到玩家数据。
- 按子域名区分内容。每类内容仍要一个域名和一条 DNS 记录。

## 代价

- 6.0.0 之前的安装包和 5.x 客户端读的文件不在这个桶里，官网不提供下载。
