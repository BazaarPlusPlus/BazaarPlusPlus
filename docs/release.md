# 产品发布

mod 与 installer 是同一个 Product Release 的两个产物。每个桌面发布版本（包括补丁版本）都产出内置当版完整 Payload 的安装器和独立的 Managed Payload 更新包：游戏内只下载兼容的 mod 更新，无法使用游戏内更新的用户可直接下载完整安装器安装当版 mod。根目录 `release/` 拥有发布模块及其测试，installer 脚本单向消费它并负责正式签名和打包。根目录 `VERSION` 是唯一手工维护的产品版本；`just release::sync` 将它投影到 package.json、Tauri、Cargo 和 README，MSBuild 直接读取它。数据库 schema、native ABI、Data Root 目录名以及用户当前安装版本保持独立。

## 入口

macOS 默认在本机 Mac 上验证和发布。提交前运行 `just installer::check` 和 `just installer::compile-macos-icon`，后者需要支持 Icon Composer 的 Xcode。PR 和推送检查在 Ubuntu 验证安装器前端和 macOS 目标的 Mod，在 Windows 验证安装器原生代码。Windows 和 Android 通过 [GitHub Actions 发版工作流](#github-actions-发版)发布。

游戏程序集由快照锁解析而不是本机 Steam 探测，所以装了游戏不再是发布机的条件。just 的安装与 Windows 约定见[开发命令](development.md)。参数以 `bun release/cli.ts --help` 为准。

```bash
just release::sync
just release::check
just release::prepare macos
just release::build macos
just release::upload macos
just release::mirror macos
just release::verify-mirror
just release::promote
just release::promote --platform macos
```

Windows 将 `macos` 换成 `windows`。`release::prepare` 和 `release::build` 默认对照本平台的 online 锁条目编译（`bazaarplusplus-mod/scripts/game.ts managed-path` 只解析这一个条目），可在平台后追加 `"-p:ManagedPath=<absolute-path>"` 换一种取包方式，但该目录仍必须哈希到某个锁条目，否则 `prepare` 在落任何文件之前拒绝；不接受编译器、版本、目标或输出目录覆盖。`build` 包含 `prepare`，但不会自动上传；`upload` 不修改 latest；`mirror` 让大陆镜像从 R2 拉取一个平台的产物，核对字节后记录地址，使用 Actions 时由工作流在上传后执行；`verify-mirror` 只读复核，不需要凭据；`promote` 发布双平台版本，`promote --platform` 只发布一个平台，见[按平台发布](#按平台发布)。`bazaarplusplus-installer/scripts/bundle.ts` 只在 `release::build` 持有的构建锁内运行。

`release/projections.ts` 的 `checkProductProjections` 是共享源码对齐入口：根 `check` 与 installer 预检查均调用它，验证版本、Payload 投影、两份 README badge、平台配置、updater endpoint 和快照锁 `bazaarplusplus-mod/build/game-libs.lock.json` 的格式（八个键齐全，条目为空或过期只告警，见 [ADR 0004](adr/0004-snapshot-lock.md)）。发布 origin 和 updater endpoint 列表由 `release/downloads.ts` 的 `RELEASE_BASE_URL` 与 `UPDATER_ENDPOINTS` 定义；Tauri 配置必须与后者逐项相等。`sync` 更新版本和 badge，不改写发布 origin。

同一入口用 `release/desktop/history-database.ts` 的 `assertHistoryDatabaseCompatibility` 比较 mod 的 `bazaarplusplus-mod/src/BazaarPlusPlus.Storage/BazaarPlusPlus.history-database.json` 与 installer 的 `bazaarplusplus-installer/src-tauri/history-database-compatibility.json`：两边必填的 `dataRootDirectoryName` 必须相同，mod 的 `historyDatabaseUserVersion` 必须是 installer `supportedUserVersions` 里最新的一项。两份 JSON 各自由项目测试钉住源码常量：mod 的 `RunLogSchemaReleaseContractTests` 对 `PathConstants.DataRootDirectoryName` 与 `RunLogSchema.LocalDatabaseSchemaVersion`，`bazaarplusplus-installer/src-tauri/src/config.rs` 的测试对 `BAZAAR_DATA_DIRECTORY`。所以只改一边的 Data Root 名称，会让该项目的测试或 `release::check` 失败。`release::prepare` 打包前对暂存 Payload 里的 mod 合约再做一次同样的比较（`release/payload/payload-zip.ts`）。

just 只转发，不缓存或跳过任何发布检查。直接调用 `bun release/cli.ts prepare|build` 时，MSBuild 参数要放在 `--` 之后；just 会自动补上。

## 发布顺序

1. 修改 `VERSION`，执行 `sync`，验证源码。本机发版时，在所发桌面平台取得 online 快照后，执行 `just verify mod::check mod::test mod::test-performance` 和 `just with-config release just mod::matrix staging ptr`；日常 PR 不再提供完整双平台与 staging/ptr 证据，不能代替此步骤。
2. 两个平台分别执行 `prepare`。游戏程序集来自本平台的 online 锁条目，构建记录会写入这个条目；本机执行前先 `just mod::fetch <platform> online`，让条目在本机可解析。online 条目尚未采集时，本机只能显式传 `-p:ManagedPath=...` 指向一个哈希到其他锁条目（如 staging）的 Managed，`prepare` 和后续 `build` 传同一个值，日志会带非 online 告警。如果 native 输入锁或受版本管理的预构建资源变化，审阅并提交这些变化。
3. 两个平台各自在干净提交上执行 `build`，托管 runner 或各自的原生宿主均可。发布相关源码必须干净；不相关的 site/analyzer 工作不会污染产品构建身份。若 `prepare` 改变了跟踪的 native 输入，先提交再重跑对应平台即可，不必因某个平台重编而跳号或重编其他未受影响的平台（见 [ADR 0001](adr/0001-product-release-promotion.md)）。
4. 在执行 `build` 的同一台机器上执行 `upload`，将当前提交（12 位短 SHA 作为 Build ID）的平台产物与候选 fragment 上传到不可变的候选目录 `candidates/<版本>/<buildId>/<平台键>/...`，并更新该平台的活跃候选指针 `candidates/<版本>/<平台键>/current.json`。
5. 每个平台上传后执行 `mirror <platform>`（工作流显式传入 `--build "$GITHUB_SHA"`）：让大陆镜像从 R2 拉取候选产物到 `<版本>/<buildId>/<文件名>`，核对字节，将记录写入候选目录，见[中国大陆镜像](#中国大陆镜像)。
6. 任一发布机执行 `promote`（可按需传 `--build <sha>`，不传时默认取各平台 `current.json` 指向的最新候选）。两个平台未齐、远端产物缺失或校验不符、任一平台没有镜像记录时均拒绝写入。全部前置校验通过后，`promote` 先写入一次写入提交点 `candidates/<版本>/<平台键>/promoted.json`，再通过 R2 服务端 `CopyObject` 将选定候选的产物复制到最终不可变目录 `<版本>/<平台键>/...`（同时按线上实时平台清单重算权威 `selfUpdatable`），最后依次写各平台的安装器入口、mod 入口和 `latest.json`。

若双平台工作流中仅一个平台上传成功，镜像任务会随矩阵失败而跳过。在相同 VERSION 的检出目录执行 `just release::mirror <成功平台> --build <原构建提交>`，再单独重跑失败平台。

一个平台先发、另一个平台稍后跟上时，第 6 步用 `promote --platform <platform>`，见[按平台发布](#按平台发布)。

各平台 `promote` 之后，先发布[更新公告](#更新公告)，再用 `/qq-announce`（各平台版本由它的 dry run 从线上清单读出）把公告和三个安装包发到 QQ 群，先发测试群确认，再发正式群。群列表和步骤见 `.agents/skills/qq-announce/`；Bot 凭据在 `config.toml` 的 `[qqbot]`；GitHub 的 `qqbot` 环境另存一份，供 `daily-report.yml` 使用。

第 2 到第 5 步，macOS 在同一台 Mac 上依次执行 `prepare`、`build`、`upload`、`mirror`，Windows 由工作流执行。第 6 步只在本机手动执行。

## 更新公告

`release/announcements.json` 是官网、安装器、Android 启动器和 QQ 群共用的公告源，格式由 `governance/announcements.ts` 校验。`releases` 是各版本的更新说明，`notices` 是带时间窗和版本范围的运营通知。`just release::publish-announcements` 只校验；加 `--upload` 会用本地文件整份覆盖 `installer/latest/announcements.json` 并清除 CDN 缓存，不发 QQ 消息。

- 公告只在 `master` 维护和上传，包括从维护分支（如 `6.x`）发布的版本。
- 官网列出 `releases` 里的全部版本，不核对它是否已发布。一个版本的公告要等 `promote` 之后才能合并到 `master`，否则下一次上传会提前公开它。
- `releases` 按版本从新到旧排列。`platforms` 只列已经发布这个版本的平台；其他平台跟上后再补进去，重新上传。每次修改都更新 `updatedAt`（UTC）。

## GitHub Actions 发版

手动触发和推送 `v<VERSION>` 标签默认只构建 Windows（`windows-latest`）。Android（`ubuntu-latest`）按游戏更新节奏单独触发。只有显式选择 `macos` 或 `both` 才会使用 GitHub 托管的 macOS runner。

```bash
gh workflow run release.yml -f platform=windows -f version="$(cat VERSION)"
gh workflow run release.yml -f platform=android -f version="$(cat VERSION)"
```

`.github/workflows/release.yml` 在桌面平台依次执行 `just release::check`、`just mod::fetch <platform> online`、所选平台的 Mod 验证（正式构建）、`just release::prepare`、`just release::build`、`just release::upload`。build 与 upload 在同一个 job 里，满足"同机"要求。正式构建在 Payload 准备、签名与上传之前补齐所选平台的 Mod 验证：桌面执行 online 检查、功能测试、墙钟性能测试及 staging/ptr 兼容编译，Android 执行宿主编译和 Core 测试。任一步失败即停止发布；Installer 的完整原生验证由 `release::build` 调用 `bazaarplusplus-installer/scripts/bundle.ts` 的 `runReleasePrechecks` 执行。`build_only` 同样执行这些验证，`dry_run` 保留仅准备 Payload 的行为。

触发方式两种：`workflow_dispatch` 填 `version`（必须等于所选 ref 上的 `VERSION`，否则在装任何工具链之前失败），或推送 `v<VERSION>` 标签。手动触发时可选 `platform`，只重建需要验证的平台。`dry_run` 在 `prepare` 之后停止，只验证取包与 Payload 准备；需要验证完整签名和打包时用 `build_only`，它保留 Actions 安装包产物而不向 R2 上传。两者同时开启时，仍在 `prepare` 后停止。`skip_preview_channels` 只跳过本次运行的 staging/ptr 兼容编译并留下警告，online 的检查和测试照常执行；用于预览通道编译失败、又不应阻塞 online 发布的情况。预览通道的 Steam buildid 低于同平台 online 时，`mod::matrix` 自动跳过它并给出警告，因为它没有 online 以外的游戏改动；这种情况不需要这个开关。

游戏程序集来自快照锁指向的 online 条目（[ADR 0004](adr/0004-snapshot-lock.md)）：条目为空时 `mod::fetch` 失败并指出要采集哪个快照，不会退回本机 Steam。原生录制插件沿用 `release/desktop/native-recorder-input.ts` 的新鲜度判断：已提交的产物新鲜就直接复用；不新鲜时在 runner 上重建，但重建会改动跟踪文件，工作流随即以具名错误失败并把差异作为 `native-recorder-inputs-<platform>` 产物上传，用 `git apply` 合入提交后重跑，不会上传一个脏构建。

除 `vite-plus-sync.yml` 的 deploy key `VITE_PLUS_SYNC_SSH_KEY`（[ADR 0017](adr/0017-vite-plus.md)）和仓库变量 `ANDROID_UPDATE_ASSIGNEE`（见[Android 发布顺序](#android-发布顺序)）外，每个 GitHub secret 和变量的名字、作用域和本地来源只在 `release/github-secrets.json` 里维护：`release` 环境持有签名 secret、大陆镜像的 SSH 私钥与 Apple 三个标识符变量；仓库级变量 `CLOUDFLARE_ACCOUNT_ID`、仓库级 secret `CLOUDFLARE_API_TOKEN`（操作员 token，所有用到它的工作流共用）放在仓库级。每个平台构建 job 先用 `.github/scripts/release-secrets.ts check` 读同一张表按平台和阶段核对，缺一个就以 `::error` 点名并说明取值来源；签名材料由同一脚本 `stage` 成 `BPP_SIGNING_SECRETS_DIR` 文件布局，与本机 `bun scripts/workspace.ts run signing` 的暂存一致。R2 的 S3 密钥对不是 secret：`release/storage/r2-store.ts` 从 `CLOUDFLARE_API_TOKEN` 推导（Access Key ID 是 token id，Secret 是 token 值的 SHA-256）。

| 名字 | GitHub 作用域 | 本地来源 | 用途 |
|---|---|---|---|
| `CLOUDFLARE_ACCOUNT_ID` | 仓库变量 | `config.toml` `[cloudflare]` | 所有 R2 桶和 site Workers 的账号 |
| `CLOUDFLARE_API_TOKEN` | 仓库 secret（Dependabot 另注册一份） | `config.toml` `[cloudflare]`，操作员 token | `mod::fetch`、`release::upload`；其他工作流的用途见 `release/github-secrets.json` |
| `TAURI_SIGNING_PRIVATE_KEY` | `release` 环境 secret | `keys/tauri-updater.key` 的内容 | updater 签名，两平台；三个平台的 Managed Payload zip 及其清单也用它（minisign） |
| `MAINLAND_MIRROR_SSH_KEY` | `release` 环境 secret | `keys/mainland-mirror-ssh-key` 的内容（OpenSSH 私钥） | `mirror` 用它请求大陆镜像拉取产物；本机由 `release` profile 原样导出 |
| `ANDROID_KEYSTORE` / `ANDROID_KEYSTORE_PASSWORD` / `ANDROID_KEY_ALIAS` | `release` 环境 secret | `keys/android-release.p12`（推送时转 base64）与 `config.toml` `[signing]` 的同名两项 | Android 发布密钥，签 Android App APK 和 interop 声明，永不轮换，见 [ADR 0009](adr/0009-android-release-key.md) |
| `APPLE_SIGNING_IDENTITY` / `APPLE_API_ISSUER` / `APPLE_API_KEY` | `release` 环境变量 | `config.toml` `[signing]` | macOS 签名与公证 |
| `APPLE_API_KEY_P8` | `release` 环境 secret | `keys/AuthKey_<APPLE_API_KEY>.p8` 的内容 | macOS 公证 |
| `APPLE_CERTIFICATE` / `APPLE_CERTIFICATE_PASSWORD` | `release` 环境 secret | `keys/developer-id.p12`（从 Keychain Access 导出的 Developer ID Application 证书含私钥，推送时转 base64）与 `config.toml` `[signing] APPLE_CERTIFICATE_PASSWORD` | 导入 runner 的临时 keychain；`bundle.ts` 在 Tauri 打包前就要 codesign 内嵌资源，所以不能交给 Tauri 自己导入 |

发版前置条件：`just secrets-check` 的清单两边都不缺。它只列名字；`just secrets-sync` 把本地有值的项写到 GitHub（`--dependabot` 同时给 Dependabot 注册操作员 token）。人工步骤只有这些：在 Cloudflare dashboard 造操作员 token（`release/storage/r2-store.ts` 只接受 Account API Token）填进 `[cloudflare]`，从 Keychain Access 导出证书到 `keys/developer-id.p12` 并把导出密码填进 `[signing]`，把镜像服务器授权的 SSH 私钥放进 `keys/mainland-mirror-ssh-key`。环境 secret 会覆盖同名的仓库 secret，所以不要在任何环境里再建仓库 secret 的副本。

大陆镜像是单独的 `mainland-mirror` job：`needs: platform`，在 `ubuntu-latest` 上按同一组平台以 `max-parallel: 1` 串行各跑一次 `just release::mirror <platform> --build "$GITHUB_SHA"`（拉取无需目录锁，串行是为了避免 HTTPS 读回争用约 4 Mbit/s 的带宽；显式传 `--build` 防止后续提交的上传覆盖当前运行的目标候选），只用操作员 token、账号 ID 和 `MAINLAND_MIRROR_SSH_KEY`。它不在构建 job 里，是为了失败后能单独重跑：同一提交重编出的非确定性字节会被该候选目录的不可变上传拒绝。job 级的 `if:` 读不到构建 job 的 `STAGE`，所以按同一规则重算：标签推送时运行，手动触发时只在 `dry_run` 与 `build_only` 都关闭时运行。构建 job 的 secret 检查在正式构建时就要求这把私钥，缺了在构建之前失败。

`promote` 不进工作流，仍按[发布顺序](#发布顺序)第 6 步在本机手动执行，只需要 `[cloudflare]` 的操作员 token：发布哪些平台、何时发布由人决定。

本机执行时，构建依赖 Bun、.NET、Rust、快照锁 online 条目解析出的 Managed 程序集（[开发命令](development.md#游戏程序集)）、平台 native 工具链和 bootstrap 资源。准备阶段会抓取并验证 Build Seed Fetch 数据。macOS 正式打包另需 Developer ID、公证和 Tauri updater 签名材料，具体本机约定见 [installer 发布文档](../bazaarplusplus-installer/docs/release.md)。源代码验证无需这些签名凭据。

## Payload 的共同事实

`release/payload.json` 定义安装路径、宿主、平台、生产者、必需文件和归属；生成的 `release/generated/Payload.targets`、TS ZIP 校验以及 Rust 安装清理共同消费它，文件列表只在这里维护。

- 每个条目的 `host` 是 `bepinex`（桌面，路径相对游戏目录）或 `melonloader`（Android，路径相对 Android App 的游戏存储，根是 `MelonLoader/`）。平台按 `release/release-platforms.ts` 的 `payloadHost` 只取自己宿主的条目，`platforms` 只能写同一宿主的平台。`Payload.targets` 按宿主出两组条目，工程用 `BppPayloadHost` 选择，缺省是 `bepinex`；installer 只读 `bepinex` 条目。
- 生产者 `android-app` 的条目由 Android App 产生，不进 mod 构建和 `Payload.targets`：`lib/arm64-v8a/` 与 `assets/` 下的条目是 Android App APK 内部的路径，APK 内部路径也只能由它产生；另一个是 Android App 每次启动前写的启动记录 `MelonLoader/UserData/BazaarPlusPlus.launch.json`。`release::build` 核对 APK 里有每一个 APK 内部条目。
- `private` 是 BPP 私有文件；`dependency` 可能与其他插件共享；`bootstrap` 是加载器设施。
- `runtime` 只参与运行时清理规则，不进入安装包；`retired` 保留清理归属，但禁止重新打包。
- 目录归属包含其子树，文件归属只覆盖该文件。用户数据目录、BundleOutbox 和第三方插件不属于 Payload Inventory。

新增或删除 Payload 文件后修改清单并执行 `sync`。源码校验会拒绝生成投影漂移、越界路径和所有权重叠。产品程序集还必须通过实际 assembly metadata 的版本校验，不能只依赖版本文本文件。

## Managed Payload 与 mod 自更新

生产者 `managed` 与 `history-contract` 的条目组成 Managed Payload，mod 自己更新它；其余条目（加载器、native、`bootstrap`、`sqlite-*` 和生产者 `updater` 的 Updater）只由 installer 或新的 Android App 更新，它们的 sha256 汇成 fragment 的 `nonManagedPayloadDigest`。决策记录见 [mod ADR 0014](../bazaarplusplus-mod/docs/adr/0014-managed-payload-self-update.md)。

- `prepare` 把 Managed Payload Manifest 写进 Payload（生产者 `managed-manifest`，安装后位于 mod 旁边）；`build` 把清单、清单签名和 `files/` 下的文件打成确定性 zip 并签名，三个平台都放在 `<版本>/<平台键>/managed/`。格式与写法见 `release/payload/managed-payload.ts`，共享样例 `release/fixtures/managed-payload/manifest.txt`。同时 `build` 会为同一份 zip 生成并签名 CDC 分片索引（`*-managed.chunks.txt`，格式与算法见 `release/payload/managed-payload-chunks.ts`）；`upload` 在上传版本目录前先把压缩后的唯一分片按内容寻址去重写入 `managed/chunks/<前两位>/<compressedSha256>.deflate`，`promote` 复核分片索引及其引用的每个分片均已落盘。老客户端与增量失败/低复用场景继续自动回退到全量 zip。
- fragment 记录 `managedPayload`、`historyDatabaseUserVersion` 与 `nonManagedPayloadDigest`。`selfUpdatable` 只给下载页用：候选上传时先占位为 `false` 以保证同提交上传确定性，`promote` 固化版本目录时再对照线上已提升的平台清单计算权威值。mod 只与正在运行的副本比较。
- 桌面 fragment 与平台清单还记录 `game`（`gameVersion`、`managedSha256`），取自构建记录的锁条目，所以对着 staging 构建时它如实记下 staging 条目。只有下载页读它，与 Game Status 比较 `managedSha256`。在它出现之前上传的 fragment 没有这一项，平台清单也就没有。
- Updater 以固定版本 1.0.0 确定性构建，同一编译器构建不变的源码时文件不变；改动它就改变 `nonManagedPayloadDigest`，所有用户都要走 installer 或新的 Android App。

## 本地准备与恢复

`prepare` 在隔离目录中复用或重建 native 输入，构建 managed 产物、校验 seed、生成一次 unsigned ZIP，并封存源文件摘要、Managed 程序集摘要、所用的快照锁条目（平台、渠道、游戏版本、sha256、buildid；Managed 目录不对应任何锁条目时拒绝准备）、seed 摘要和 Payload 文件 hashes/modes。最终校验全部成功后才切换当前平台的 SourceForBuild、ZIP 与 native 输入锁；另一个平台不变。

准备和整个 installer 构建共享一个进程锁，覆盖校验、签名、bundle 和最终 artifact manifest。打包结束重新检查 unsigned 来源、源码及 Git 身份；失败不会留下上一轮可上传的 artifact manifest。macOS 签名只变换 ZIP 中的副本，最终分发 hash 由 artifact manifest 记录。

切换过程留下恢复 journal。异常退出后预检查拒绝继续打包；重新执行 `prepare` 会在持锁状态下恢复上一组目录，再开始准备。活进程的锁不能抢占；同一主机已退出进程的锁可以回收。极短的锁获取阶段若被中断，残留的 `payload.lock.claim` 会阻止并发抢锁，需要确认没有发布进程后再人工清理该空目录。`bun release/cli.ts assert-build-owner` 是 installer 打包使用的内部只读协议：校验构建 token、主机和活进程，不获取锁、不准备资源。常规调用者使用 `release::build`。来源记录失效或文件被修改时重新准备，不手工补写记录。journal 无法验证时停止并检查备份，不删除它来绕过检查。

## 远端发布

发布产物放在公开桶 `bazaarplusplus-public` 的 `installer/` 前缀下，对外地址是 `https://cdn.bazaarplusplus.com/installer`（`RELEASE_BASE_URL`）。同一个桶还放 analyzer 的 `metrics/v6/` 和 `just release::mod-data` 上传的 `mod-data/`，见 [ADR 0007](adr/0007-one-public-bucket-and-domain.md)。新桶从 6.0.0 开始，之前的版本不在里面。

上传使用 R2 S3 条件写，凭据是操作员 token 与账号 ID：

- `CLOUDFLARE_API_TOKEN`：必须是该账号的 Account API Token，User API Token 会被拒绝
- `CLOUDFLARE_ACCOUNT_ID`

S3 密钥对由 `release/storage/r2-store.ts` 从 token 推导（一次 `GET /accounts/{account_id}/tokens/verify` 取 token id 作 Access Key ID，token 值的 SHA-256 作 Secret），每个进程只验证一次。它们只由 `upload` / `mirror` / `promote` 与 `build --platform android` 读取；不要放入 Git。此流程不使用 Wrangler 登录态，因为该 CLI 没有提供这里需要的 ETag 条件写。

对应的 just 命令通过 `scripts/workspace.ts` 的 `release` profile 从 `[cloudflare]` 接入这两个变量，并按 `release/github-secrets.json` 原样导出 `keys/` 里的 `MAINLAND_MIRROR_SSH_KEY`；`build` 通过临时签名目录接入 `[signing]` 与 `keys/`。配置初始化、已有环境变量的优先级和本机状态检查见[开发命令](development.md#新-clone-与本地配置)。直接执行 `bun release/cli.ts` 仍要求调用者提供环境。

候选目录 `candidates/<版本>/<buildId>/` 中的单次构建对象与已固化到 `<版本>/` 目录中的正式发布产物均不可变：相同 bytes 的重试成功；未提升前修复问题只需在新提交上重新 `upload` 得到新的 `<buildId>`，不必跳号；已开始或已完成 `promote`（写入 `promoted.json` 或平台清单）后，修改该平台必须发布新版本。上传先固定所有本地文件内容并复查 hashes，避免并发本机构建污染远端路径。读取失败、权限错误和服务错误都不是“文件不存在”。

`promote` 验证候选安装器及 Managed Payload 的完整性后，先写入一次写入提交点 `candidates/<版本>/<平台键>/promoted.json` 锁定选定候选和当时算出的 `selfUpdatable`，重试沿用这两个值。随后通过 R2 服务端 `CopyObject`（`cf-copy-destination-if-none-match: *`）将候选产物复制到最终 `<版本>/<平台键>/...` 并写出最终 `.sig`、镜像记录与 fragment，然后以 ETag compare-and-swap 依次写入各平台的安装器入口 `latest/<平台键>.json`、mod 入口 `latest/mod/<平台键>.json`，最后写入 `latest.json`。两个平台入口使用同一份 Platform Release Manifest，包括版本、该平台的 `gitCommit`、发布时间与下载地址；没有单独推进 mod 版本的命令。有其他发布者抢先写入时重新检查版本，不能用旧版本覆盖新版本。重复发布同版本只能确认已有事实（显式传 `--build` 时会核对已发布/已提交的提交一致），不能替换它们。回退产品行为需要发布一个更高版本号的修复版本。多个清单的写入不是原子事务：中途失败时命令报错，重跑同一次 `promote` 会按 `promoted.json` 续传并补齐剩余对象与 mod 入口，即使 `latest.json` 已是该版本也会补齐；确认旧 lockstep 版本不会回退已经领先的平台。

`release/downloads.ts` 是浏览器可消费的发布事实入口，统一发布 origin、平台键、安装器与 mod 清单路径（`platformManifestPath`、`modManifestPath`）、updater endpoint 列表，读取大陆镜像地址的 `decodeMainlandDownloadUrl`，以及读取 Android 平台清单的 `decodeAndroidDownload`。共享样例有两组：`release/fixtures/latest.json` 是双平台的 Release Manifest，由发布 writer 测试、mod 更新检查和 Tauri updater 字段校验消费；`release/fixtures/latest/<平台键>.json` 是各平台的 Platform Release Manifest，三个平台版本不全相同，由官网测试、mod 测试和 writer 测试消费。这四份样例是发布流水线的产物：`release/cli.test.ts` 的 `publish pipeline reproduces the shared fixtures` 在临时 git 仓库里用真实的 `main()` 跑完双平台 3.1.1、Windows 单平台 3.1.2 的 upload 与 promote，再把同一提交的 Android 3.1.2 产物与 fragment 放进内存 store，执行 `promote --platform android`，最后把 manifest 与样例逐字节比对，并检查 mod 入口与对应安装器入口的字节相同，其中提交哈希换成样例里的合成值。镜像记录由测试直接写入：样例保留各消费者钉住的蓝奏云时期地址，而 `mirror` 从镜像主机推导地址，产生不了它们；`mirror` 本身由同一文件的 `mirror pulls the uploaded App APK…` 经 `main()` 验证。更新样例只有一个办法：`BPP_UPDATE_GOLDENS=1 bun run vp test run release/cli.test.ts` 重新生成，并在同一个 PR 里跑 `just site::test mod::test`。

lockstep 平台（Windows 与 macOS）的 Platform Release Manifest（`latest/<平台键>.json`）和双平台的 Release Manifest（`latest.json`）形状相同：保留 Tauri updater 的 `platforms` 字段，并在 `downloads` 中提供该平台真实的安装器地址和大陆镜像地址 `mainlandUrl`。Android 的平台清单没有 `platforms` 字段，大陆镜像地址同样在 `downloads["android-aarch64"].mainlandUrl`，见 [Android 发布](#android-发布)。官网读不到 manifest 时显示 GitHub 下载入口。

## 按平台发布

每个平台各有一份 Platform Release Manifest，可以处于不同版本。本节说的"两个平台"是 lockstep 平台 Windows 与 macOS；Android 见 [Android 发布](#android-发布)。installer 的 updater endpoint 按 `UPDATER_ENDPOINTS` 的顺序先读平台文件，Tauri 会把占位符替换成本平台的键；平台文件返回非 2xx、网络出错，或 JSON 不是有效的 updater 清单时，才回退到 `latest.json`（正文不是 JSON 时 Tauri 直接报错，不回退），此时客户端会把落后的双平台版本当成最新，所以发布后用 `verify-mirror --latest` 确认平台文件可读。官网读平台文件；mod 通过 [ReleaseManifestEndpoints.ForPlatformKey](../bazaarplusplus-mod/src/BazaarPlusPlus.Core/Infrastructure/ReleaseManifest/ReleaseManifestEndpoints.cs) 读取独立的 mod 入口，已知平台请求失败时不回退到安装器入口。两个入口共用清单格式。`latest.json` 只在两个平台版本相同时推进，它表示"两个平台都发布了的最新版本"。决策记录见 [ADR 0001](adr/0001-product-release-promotion.md)。

`promote --platform <platform>` 只写该平台清单的两个入口，写完后检查另一个平台：版本相同就顺带推进 `latest.json`，不同就保持不变并在日志里说明。规则：

- 同一产品版本的各平台允许来自不同的 Git commit（[ADR 0001](adr/0001-product-release-promotion.md)）。每个 `Platform Release Manifest` 始终记录本平台的 `gitCommit`；`latest.json` 在双平台提交相同时保留顶层 `gitCommit`，不同时改为输出按平台键索引的 `gitCommits`。
- 每个平台的版本只前进，同版本重复执行只是确认，不能替换已发布的事实。
- 镜像记录在该平台的 manifest 发布后冻结；`verify-mirror --latest` 逐平台复核各自的 manifest。

## iOS（TestFlight）

iOS 通过 TestFlight 独立发布，不参与桌面端的锁步发布或 Android 发版。短版本固定为 `CFBundleShortVersionString = 6.8.0`，内嵌模组跟随根目录的 `VERSION`。构建号 `CFBundleVersion` 采用 `<modCode>[.<revision>]`，首段为模组版本编码，同一模组版本再次上传时从 `--revision 1` 开始递增。

在 Mac 上运行 `just ios::testflight`，完成签名归档、校验和上传。无人值守时可在本机 `config.toml` 的 `[signing]` 中配置 App Store Connect API Key。构建准备、凭据和版本示例见 [iOS 发布指南](../bazaarplusplus-ios/README.md#侧载与-testflight)。

## Android 发布

Android 是第三个发布平台（平台键 `android-aarch64`），不进 `latest.json` 的 lockstep 集合，决策记录见 [ADR 0012](adr/0012-android-app.md)。每个产品版本发布三样东西，都在公开桶的 `installer/` 下：

| 产物 | 对象键 | 完整性 |
|---|---|---|
| Android App APK，携带下面两个 zip | `<版本>/android-aarch64/app/BazaarPlusPlus_<版本>_android-aarch64.apk` | Android 发布密钥的 APK 签名 |
| Interop Package | `android/interop/<zip 的 sha256>.zip`，按内容寻址 | interop 声明的 SHA256withRSA 签名 |
| Managed Payload zip | `<版本>/android-aarch64/managed/` | minisign 签名，由 Updater 验证 |

对象键、Android App 的 `versionCode`（`androidAppVersionCode`）、`nonManagedPayloadDigest` 的算法（`androidNonManagedPayloadDigest`）以及 fragment（`kind: 'android-app'`）与平台清单的字段都由 `release/android/android-manifest.ts` 定义。平台清单 `downloads["android-aarch64"]` 的字段顺序是 `ANDROID_RELEASE_FIELDS`，有镜像记录时最后加 `mainlandUrl`。interop 声明的字节、签名与验证由 `release/android/android-interop.ts` 定义，共享样例在 `release/fixtures/android-interop/`。同一份 Interop Snapshot 只有一个 Interop Package，用这份快照的各次发布共用同一个对象。

```bash
just release::promote --platform android
```

`promote --platform android` 校验三样产物在 R2 上存在且大小、sha256 与 fragment 一致，锁定 `promoted.json` 并将候选产物服务端复制到 `<版本>/android-aarch64/`，再依次写入 `latest/android-aarch64.json` 与 `latest/mod/android-aarch64.json`，从不推进 `latest.json`。它和桌面一样要求大陆镜像记录或 `--without-mainland-mirror`，见[中国大陆镜像](#中国大陆镜像)。Android App 携带的发布文档（`androidCarriedRelease`）仍指向最终公开路径且不含镜像地址。Android 可跳过版本，也可与桌面来自不同提交（[ADR 0001](adr/0001-product-release-promotion.md)）。

签名证书分两层检查，`upload` 与 `promote` 都执行（[ADR 0009](adr/0009-android-release-key.md)）：Android App APK 的证书必须等于 `ANDROID_RELEASE_SIGNER_SHA256` 钉住的发布证书；已提升的平台清单有 `app` 时，还必须等于它的 `app.signerSha256`。

### Android 发布顺序

官方 APK 更新后，`.github/workflows/android-apk-watch.yml` 定时比较一次发行商 APK 的 Content-Length 和 ETag：大小对照锁定 APK 在私有桶里的大小，ETag 对照锁条目的 `apkEtag`（`bun release/snapshots/game-libs.ts official-apk`，不下载）。手动采集的条目 `apkEtag` 为 null，只比大小。任一项不一致，或手动触发时选了 `force`，它就在 Linux runner 上下载 APK 并核对 sha256。之后分三种情况：

- **没变**：sha256 与锁相同。ETag 也相同就什么都不做。ETag 变了，它只开一个记录新 ETag 的 PR，不升版本号，否则以后每次检查都会重新下载。
- **只改内容**：sha256 变了，它采集新的 `android-publisher` 条目（记下下载时的 ETag），再用 `bun release/snapshots/game-libs.ts android-change` 对照采集前的锁条目（`captureKind`）。`il2cppSha256` 与 `metadataSha256` 都没变，就是只改内容。Android App 只按游戏代码哈希（这两个哈希）判断，所以已发布的 Android App 在新游戏上照常运行 BazaarPlusPlus，不需要新的适配，也不需要发布。它照常执行 `mod::publish android publisher`：定时比较要在私有桶里读锁定 APK 的大小，锁条目也必须能只靠私有桶取回。interop 与锁定的相同（`captureKind` 核对 `interopSha256`，不同就报错，要人工检查采集工具链），所以不再跑 Android Mod 的构建检查。PR 只改锁文件，不升 `VERSION`。
- **代码变了**：任一个哈希变了。上传输入之后，它跑 `mod::android-build` 和 `mod::test-core`，再开一个只改锁文件的 PR，不升 `VERSION`。在适配它的版本发布之前，下载页的 Android 卡片显示"未适配，适配中"。

这些 PR 由 `GITHUB_TOKEN` 创建，不会触发检查，所以检查结果写在 PR 正文里。仓库设置里要允许 GitHub Actions 创建 PR。锁或打开的锁 PR 记录了官方 APK 之后，工作流把它的游戏写进公开的 `game-status/android.json`（`bun release/snapshots/game-libs.ts android-game-status`），下载页用它判断 Android 是否已适配。

同一工作流定时读取美国区 Google Play 商店页。页面版本比 `android-play` 更新时，每个版本开一个 Issue。Google Play 的 APK 仍由人从已更新的设备采集（[ADR 0004](adr/0004-snapshot-lock.md)）。Cpp2IL 只能在 Linux x64 上生成 interop，所以生成交给工作流：

1. 在装了新 Play 版的设备上，用 `adb shell pm path com.tempogames.thebazaar` 列出 `base.apk` 与 split，逐个 `adb pull`。
2. 上传到私有桶，命令打印逗号分隔的 sha256，base 在前：

   ```bash
   just with-config release bun release/snapshots/game-libs.ts upload-apks --apk base.apk --apk split_config.arm64_v8a.apk
   ```

3. `gh workflow run android-apk-watch.yml -f play_apks=<上一步的输出>`。这次运行不看发行商 APK：它取回这些 APK，采集 `android-play`，上传输入，按 `BppAndroidSource=play` 跑 Android Mod 的检查，再按上面的规则开只改锁文件的 PR。它不写游戏状态。采集的 APK 与锁相同（`unchanged`）时，它什么都不提交就结束。

仓库变量 `ANDROID_UPDATE_ASSIGNEE` 指定安卓版更新提醒的 GitHub 账号。工作流将 Play 更新的 Issue 和发行商 APK 内容或代码更新的 PR 分配给该账号。账号在 GitHub 通知设置中为 Participating 开启 Email 后，会收到分配邮件。

`VERSION` 只在发版时升（[ADR 0016](adr/0016-one-game-compatibility-rule.md)）：代码变了的锁 PR 合并后，由人另开一个升 `VERSION` 的 PR，合并后从下面第 1 步开始发布。

```bash
just with-config release just mod::fetch android publisher
just with-config release just mod::fetch android play
just release::prepare android
just release::build android
just release::upload android
just release::mirror android
just release::promote --platform android
```

1. 在目标 `VERSION` 对应的干净提交上构建（可与桌面不同提交，见 [ADR 0001](adr/0001-product-release-promotion.md)）。本机发版在取包后，对每个来源执行 `BppAndroidSource=<publisher|play> just verify mod::android-build mod::test-core`。`mod::fetch android <来源>` 把锁条目 `android-<来源>` 的 Interop Snapshot 与 Loader Release 取到 `bazaarplusplus-mod/game-libs/`。
2. `prepare` 为每个 Android 来源构建一个 Game Adaptation（[ADR 0012](adr/0012-android-app.md)）：对照这个来源锁定的 interop 与 Loader Release 编译 Android 宿主，暂存到 `target/android/<来源>/payload/`，并核对暂存的 Android Payload 恰好是 Payload Inventory 里由 mod 构建产生的 `melonloader` 条目：清单要求而宿主没有产出的文件会被逐一点名。每个来源用自己的 interop，所以 `prepare` 拒绝 `-p:InteropPath=`；`-p:LemonLoaderPath=` 仍可覆盖，但覆盖的必须是锁条目钉住的那一份。
3. `build` 重做 `prepare`，然后对每个来源：
   - 把 Payload 打成确定性的 Managed Payload zip（对象键 `<版本>/android-aarch64/managed/<来源>/`），用 Tauri updater 私钥签名；签名走 installer 依赖的 Tauri CLI（Bun Workspaces 用根 `bun.lock` 锁定并装到根 `node_modules`），所以要先在仓库根目录执行 `bun install --frozen-lockfile`。
   - 用 `buildInteropPackage` 打 Interop Package，用 Android 发布密钥签它的 `release <版本>` interop 声明。私钥由 `openssl pkcs12` 经密码文件从 keystore 取出，只放在系统临时目录，签完即删；keystore 里的证书必须是钉住的发布证书。
   - 所有来源的 `nonManagedPayloadDigest` 必须相同，因为 App 只带一份运行时；不同就停止。
   - 用 `release/android/android-app.ts` 的 `stageAndroidAppRuntime` 暂存 Android App 携带的运行时，写进算好的 `nonManagedPayloadDigest`，运行时用本机的 `xz` 命令压缩；Updater 取自 Payload 里的同一份文件。再用 `stageCarriedRelease` 把所有来源的 interop 与 Managed Payload 各合成一个 xz 归档，和索引 `packages.json`、`androidCarriedRelease` 写的文档一起放进 `assets/bpp-release/`，所以新装的 App 不用下载就能运行这个版本。
   - 在 `bazaarplusplus-android/` 跑 Gradle 的 `assembleRelease`，传入 `-Pbpp.version`、`-Pbpp.versionCode` 与 `-Pbpp.runtimeDir`。需要 Android App 工具链锁（`bazaarplusplus-android/toolchain.lock.json`）钉住的 JDK 与 SDK。
   - 用 `zipalign` 对齐，用 `apksigner` 和 Android 发布密钥签名；keystore 密码只经文件传给 `apksigner`。`apksigner verify --print-certs` 报告的证书必须是钉住的发布证书。再从 APK 里读回 `assets/bpp-runtime.json`，它的 `nonManagedPayloadDigest` 必须等于 fragment 的值；`assets/bpp-release/` 必须是这次构建暂存的版本，并包含每个来源的两个包。

   步骤与工具查找见 `release/android/android-release.ts` 的 `buildAndroidRelease` 与 `resolveBuildTools`。签名材料的来源见上面的 secret 表。所有输出都在工作区根的 `target/android/`：APK，每个来源的 `<sha256>.zip` 与它的 `.statement` 和 `.statement.sig`、Managed Payload zip 与 `.sig`，以及构建回执 `android-aarch64.json`。
4. `upload` 在同一台机器上用流式条件写依次上传 Android App APK、每个来源的 Interop Package 与 Managed Payload zip，再写每个 `.sig`，最后写候选 fragment 并更新 `candidates/<版本>/android-aarch64/current.json`（均按当前 12 位短提交哈希隔离）。Interop Package 的键已有相同字节时不再上传，字节不同时拒绝。权威 `selfUpdatable` 在 `promote` 时对照已提升的平台清单计算，与桌面相同。上传停在 fragment 之前时，用同一次构建再跑 `upload` 即可续传；同一提交重新构建得到的 APK 字节不同，会被该候选路径的已上传对象拒绝，需要新提交换取新的 `<buildId>`（不必升版本号）。
5. `mirror android`：让大陆镜像拉取 Android App APK，核对字节并记录地址。
6. `promote --platform android`。

`.github/workflows/release.yml` 的 `platform: android` 在 `ubuntu-latest` 上跑第 1 到 4 步，`mainland-mirror` job 再跑第 5 步；构建前先按工具链锁装 JDK 与 SDK 包，标签推送只构建 Windows。`dry_run` 只跑到 `prepare`。构建回执和产物（Android App APK，每个来源的 Interop Package 及其声明与签名、Managed Payload zip 及其签名）都留作 Actions 产物；`build_only` 不上传 R2，用于在干净的 AVD 上验收。

## 中国大陆镜像

Mainland Mirror 是自建服务器上的安装包或 Android App APK 副本，只作为大陆网络下手动下载的兜底，不是第二个发布来源，也不能充当 updater endpoint。镜像主机、SSH 目标和钉住的主机公钥由 `release/storage/mirror.ts` 的 `MAINLAND_MIRROR` 定义；6.4.3 的记录在另一台服务器上，不受它影响。决策记录见 [ADR 0002](adr/0002-mainland-mirror-check.md)。

`mirror --platform <platform> [--build <sha>]` 按 12 位短 SHA 或完整提交 SHA 读取候选 fragment，省略 `--build` 时读 `candidates/<版本>/<平台键>/current.json`。该平台已经发布此版本或更高版本，或此版本已开始提升时，命令在连接镜像前拒绝执行。

发布端用临时私钥和只含钉住公钥的 `known_hosts` 连接 `bpp-mirror@1.14.150.142`，结束即删。私钥来自 `MAINLAND_MIRROR_SSH_KEY`，工作流从 `release` 环境 secret 取，本机由 `release` profile 从 `keys/` 导出。SSH 启用 `ConnectTimeout=30`、`ServerAliveInterval=15` 和 `ServerAliveCountMax=3`。强制命令只接受版本、Build ID、文件名、候选 URL、字节数和 SHA-256，且 URL 必须使用 `https://cdn.bazaarplusplus.com` 和精确路径 `/installer/candidates/<版本>/<buildId>/<平台键>/<目录>/<文件名>`，桌面用 `installer`，Android 用 `app`。

镜像主机从 R2 直接下载到目标目录内的独立临时文件，校验落盘大小和 SHA-256 后以 0644 权限通过硬链接原子发布。已有文件（包括并发发布的文件）必须完全一致，否则报错并保留原文件。操作员查明原因并移走错误文件后才能重试。发布端再从 `https://1.14.150.142/bazaarplusplus/<版本>/<buildId>/<文件名>` 完整读回，比较大小和 SHA-256，写入 `candidates/<版本>/<buildId>/<平台键>/mirror/mainland.json`。`promote` 将记录固化到 `<版本>/<平台键>/mirror/mainland.json`，组装成 `downloads[平台键].mainlandUrl`。官网和 installer 只从 manifest 读取，没有地址就不显示大陆入口。

核对结果分三类：`verified`、`missing-or-different`（404，或大小、sha256 不符；`Content-Length` 与产物大小不符时不读正文直接判定）、`unverifiable`（网络错误、超时或其他 HTTP 状态）。镜像带宽约 4 Mbit/s，读回 67 MB 的 APK 要 2 到 3 分钟，超时按分钟计。`--allow-unverified-mirror` 只放宽这一步：把未通过的地址记录为 `verified: false` 并打印警告；远程拉取、校验或发布失败始终是错误。核对只能证明核对那一刻服务器上的字节。

记录在该平台提升前可以重写，提升前重跑 `mirror` 无害；提升后 `mirror` 拒绝再写，写入前后都会复查，提升与记录撞车时以已发布的地址为准。`promote` 缺少任一平台的记录时拒绝写入，`--without-mainland-mirror` 显式跳过并打印警告，跳过的平台这个版本不能再补上；确认已发布的版本不需要记录。`verify-mirror` 不需要 R2 凭据，用同样的字节核对：默认复核 VERSION 下 Windows 与 macOS 已记录的镜像，`--platform` 只看一个平台，Android 要用 `--platform android`；`--latest` 逐平台复核线上三个 `latest/<平台键>.json` 里的地址，不限主机，也可加 `--platform`；显式跳过镜像的平台报告为 `waived`，不算失败。发布后的例行核对用 `--latest`，因为 VERSION 通常已经提前推进。

### 切换镜像主机

合并前后暂停镜像任务，确认旧任务已结束，保留管理员 SSH 会话。旧发布脚本与新强制命令不兼容。用管理员账号把本次提交的 `release/mirror-server/` 复制到 `1.14.150.142` 的私有目录，在服务器上进入该目录执行以下命令。主机需有 Bash、GNU coreutils、curl、OpenSSH 和 systemd，现有 `bpp-mirror` 账号应能写入 nginx 对应的 `/srv/bpp-mirror/bazaarplusplus`。

```bash
sudo bash ./install.sh
sudo sshd -T -C user=bpp-mirror,host=localhost,addr=127.0.0.1 | grep -i '^clientalive'
```

脚本打印 root 专用备份目录，可重复执行。它只改写一条指向上述根目录的旧 `rrsync -wo -no-del -no-overwrite` 或已迁移的强制命令，保留原公钥，找不到唯一匹配时停止。目标是 `command="/usr/local/bin/bpp-mirror-pull /srv/bpp-mirror/bazaarplusplus",restrict`。脚本在 `/etc/ssh/sshd_config.d/bpp-mirror.conf` 为该账号设置 `ClientAliveInterval 15` 和 `ClientAliveCountMax 3`，通过 `sshd -t` 和生效值检查后重载，再原子替换 `authorized_keys`。无需新增 secret 或开放写入接口。

确认输出为 15 和 3，再从新版发布端对已上传、尚未提升的候选执行 `just release::mirror android --build <sha>` 和 `just release::verify-mirror --platform android --build <sha>`，看到 `verified` 后恢复任务。旧工作流的重跑仍用旧代码。需要回退时，先暂停任务，恢复首次备份的 `authorized_keys`（属主 `bpp-mirror`、权限 0600）及原配置片段（原来没有则移除），通过 `sshd -t` 后重载 SSH，并配套回退发布端。

## 验证

- 根目录：先执行 `bun install --frozen-lockfile`，再运行 `just release::check` 和 `just release::test`；发布测试覆盖 CLI guard、投影漂移、Payload 事务和 Release Manifest，程序集集成用例需要 .NET SDK；全仓库源码检查与测试分别为 `just check`、`just test`。
- installer：`just installer::check`；真实准备后在 installer 目录使用 `bun run verify --release-platform macos`（或 `windows`）。
- mod：`just mod::build`、`just mod::test`。mod 直接对照 `ManagedPath` 下的游戏自带库编译（[mod ADR 0010](../bazaarplusplus-mod/docs/adr/0010-compile-against-game-supplied-libraries.md)），所以 `prepare` / `build` 的 Release 编译就是对该 Managed 的兼容检查；反射调用和运行时语义不在其中。
- site：`just site::test`、`just site::check`。

没有对应平台的本机工具链、Payload 来源记录或签名材料时，不能以源码测试通过代替正式平台包验证。
