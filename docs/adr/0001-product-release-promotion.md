# 产品版本、候选构建与按平台提升

## 背景

mod 是 installer 的 Payload，不是单独发布的产品。一个产品版本有三个发布平台：Windows、macOS 和 Android。每个平台分开构建、签名和上传。常常一个平台已经上传，另一个平台还要修。

已装的客户端写死了发布契约：Tauri updater 的 endpoint 路径、mod 与 Android App 的清单路径、三段版本号，以及 Android App 对 Managed Payload 地址的逐字比较。一个版本公开以后，这些契约就不能再改。

## 决定

**一个产品版本。** 根目录 `VERSION` 是唯一的产品版本。mod 与 installer 共用 Payload Inventory（`release/payload.json`）。数据库 schema、native ABI、Data Root 目录名和用户已装的版本各自保持独立语义。共用清单不扩大卸载范围。运行时 catalog、发布清单和 Build Seed Fetch 的生命周期分开，见 [mod ADR 0007](../../bazaarplusplus-mod/docs/adr/0007-remote-data-and-release-boundaries.md)。

**每个桌面版本都是完整发布。** 每个桌面版本（包括补丁版本）都发布完整安装器、安装器 updater 包和 Managed Payload。mod 自更新只换 Managed Payload（[mod ADR 0014](../../bazaarplusplus-mod/docs/adr/0014-managed-payload-self-update.md)）。游戏内不能更新时，用户总能下载含当版 mod 的完整安装器。

**准备与打包共用一个锁。** `prepare` 与 installer 打包共用一个进程锁。来源记录封存输入和 unsigned 产出。签名只改副本，签名后的分发 hash 另记在 artifact manifest（`release/desktop/artifact-manifest.ts`）。

**先上传候选构建。** `upload` 不写正式版本目录，只写候选目录 `candidates/<version>/<buildId>/<platform>/`。Build ID 是该平台干净构建提交的 12 位短 SHA。候选对象不可变。按内容寻址的对象（Managed Payload 分片、Android Interop Package）留在自己的键下，各候选共用。提升前，一个平台可以从新提交重新上传，得到新的 Build ID。这不需要升 `VERSION`，也不影响其他平台的候选。

**提升是唯一的定稿步骤。** `promote` 先做全部校验，任何一项失败都不写入。校验通过后，它先写一次性的提交点 `candidates/<version>/<platform>/promoted.json`，锁定所选的 Build ID。然后它在 R2 服务端把候选对象复制到不可变目录 `<version>/<platform>/`，再写清单。中途失败时，重跑沿用 `promoted.json` 里的 Build ID。从写入 `promoted.json` 起，这个平台的这个版本就固定了。要修改它，必须发新版本。

**每个平台一份 Platform Release Manifest，发到两个入口。** 同一份清单写到 `latest/<platform>.json`（installer 与官网读）和 `latest/mod/<platform>.json`（mod 与 Android App 读）。两个入口的字节相同。它们没有各自的版本线，也没有第二套协议。各平台可以处在不同版本。

**`latest.json` 只在 lockstep 平台同版本时推进。** lockstep 平台是 Windows 与 macOS（`LOCKSTEP_PLATFORM_KEYS`）。installer 先读本平台的文件。读不到时（非 2xx、网络错误，或 JSON 不是有效的 updater 清单），它回退到 `latest.json`（`UPDATER_ENDPOINTS`）。所以 `latest.json` 不能跑到任何一个 lockstep 平台前面。它是两个平台都已提升的最新版本。两个平台的提交相同时，它记顶层 `gitCommit`；不同时，它记按平台键的 `gitCommits`。

**Android 是发布平台，但不在 lockstep 集合里。** Android 跟随游戏 APK 的节奏。它可以跳过版本，从不推进 `latest.json`，也从不拖住桌面发布（[ADR 0012](0012-android-app.md)）。

**写入规则。** 所有清单都用 R2 S3 的 ETag 条件写。每个平台的版本只前进，不回退。同一版本重复提升只确认已有事实，不替换它们。多个对象的写入不是原子事务。中途失败时，重跑同一条 `promote` 补齐。

## 否决的方案

- **一个平台上传后就推进 `latest`，或无条件覆写。** 前者让客户端看到半个版本。后者让较慢的旧发布覆盖新发布。
- **只有一份 `latest.json`，所有平台齐了才推进。** 曾经这样做。一个平台的修复要等另一个平台也完成构建、签名和公证，所以改为每个平台一份清单，`latest.json` 只作回退。
- **`latest.json` 的版本取较高的平台，落后平台仍指向旧包。** Tauri 的静态清单只有一个顶层 `version`。落后平台的客户端看到更高的版本，下载旧包，装完后又看到"更新"，反复安装。
- **从 `latest.json` 去掉落后平台的键。** 落后平台的客户端看到更高的版本，却找不到自己的键。Tauri 报 `TargetNotFound`，检查失败。
- **服务端按请求生成清单。** 只有 URL 里的 `{{target}}`、`{{arch}}` 占位符带平台信息，固定的 `latest.json` 请求不带。按平台的静态文件已经够用。
- **一个版本号只对应一个提交。** 曾经这样要求，`upload` 也直接写正式版本目录。后来有一次，两个平台已经上传，第三个平台在 `prepare` 时才发现要新提交。新提交被同提交检查拦住，正式版本目录又已被先上传的平台占用。这个版本还没有任何用户见过，却只能跳号，三个平台全部重编。所以放弃这条要求，改用候选构建。
- **公开清单的地址直接指向候选目录。** Android App 逐字比较 Managed Payload 与分片索引的地址，要求它们在 `<version>/android-aarch64/managed/<source>/` 下（`PlatformManifest.java` 的 `Artifact.exact`）。Android App 携带的发布文档在提升前就打进 APK，也用正式路径。所以提升时要复制到正式目录。
- **用 SemVer 的 `+build` 作对外版本。** Android App（`StrictJson.VERSION`）、`assertProductVersion` 和 mod 的 Updater 只接受三段 `x.y.z`。Tauri 用的 semver 按字典序比较 `+build`，提交哈希的字典序与构建先后无关。
- **只发 mod 的版本，复用旧的桌面安装器。** 这要维护一张 installer 最低版本兼容表。不能用游戏内更新的用户也拿不到含当版 mod 的安装器。

## 代价

- 发布需要 R2 S3 凭据。
- 修复已提升的产物必须升版本号。
- 同一个版本号在不同平台可能来自不同提交。排查时要看各平台清单的 `gitCommit`。
- endpoint 路径和平台键是永久契约，只能追加。
- 每个桌面版本都要承担完整安装器的打包、签名和公证。
- 每个平台多一个 mod 入口对象。提升多一步服务端复制和一个 `promoted.json`。
- 废弃的候选构建留在 R2 的 `candidates/` 下，要另外清理。
- 同一提交重新构建时，不确定的签名字节会撞上已上传的候选对象。这时要用新提交换新的 Build ID。
