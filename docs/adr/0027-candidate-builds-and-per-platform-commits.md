# 候选构建与按平台独立提交

状态：已接受（2026-11-30）

## 背景

[ADR 0001](0001-product-release-promotion.md) 与 [ADR 0003](0003-per-platform-release-promotion.md) 规定：每个产品版本只对应一个 Git commit，且 `upload` 直接以不可变方式写入 R2 的 `<版本>/<平台键>/...`。在 `6.5.0` 发版中，Android 与 Windows 先上传了不可变产物，随后 macOS 因 `native-recorder-input.lock.json` 过期在 `prepare` 阶段失败。即使 `6.5.0` 尚未 `promote`（任何用户都未见过该版本），修复锁文件产生的新提交也无法复用 `6.5.0`——既有跨平台同提交检查拦截，又有 `<版本>/` 目录已被先传平台占用的不可变冲突——被迫废弃 `6.5.0` 跳号到 `6.5.1` 并重编三端。

另一方面，现网已安装客户端写死了面向用户的版本号与已发布路径契约：

- Android App（`bazaarplusplus-android/app/src/main/java/com/bazaarplusplus/android/release/StrictJson.java`、`PlatformManifest.java`、`ReleaseOrigin.java`）强制要求 `version` 为严格三段 `x.y.z`，且对 `managedPayload.url` 与 `chunkIndex.url` 执行精确字符串比对（`Artifact.exact`），必须等于 `<origin>/<version>/android-aarch64/managed/<source>/...`；
- Mod Updater（`bazaarplusplus-mod/src/BazaarPlusPlus.Updater/Shared/ManagedPayloadManifest.cs`）只接受三段 `x.y.z` 且按三段版本严格递增换入；
- Tauri Updater 遵循 SemVer 2.0，忽略 `+build` 元数据的优先级比较。

因此，“已 `promote` 的对外版本号不可变、修复已发布版本必须升版本号”仍是必须守住的底线；需要解耦的是 **`promote` 之前的候选构建阶段**，以及**同一产品版本跨平台允许来自不同提交**的约束。

## 决定

### 1. 两阶段发布：候选构建区（Candidate Build）→ `promote` 时 R2 服务端固化

- 引入 **Candidate Build** 与 **Build ID**（`candidateBuildId` in `release/manifest.ts`）：取该平台干净构建的 12 位小写短 Git commit SHA（CLI `--build` 同时接受 12 位短 SHA 或完整 40–64 位 SHA，传完整 SHA 时严格校验完整提交一致）。
- `upload` 将所有按版本存放的平台产物、独立 `.sig` 文件与候选 fragment 写入不可变的候选前缀 `candidates/<version>/<buildId>/<platform>/...`；内容寻址对象（CDC 分片 `managed/chunks/` 与 Android `android/interop/<sha256>.zip`）仍在原内容寻址键下跨候选共享。上传完成后，更新可替换指针 `candidates/<version>/<platform>/current.json` 指向当前 `buildId`。
- 候选 fragment 里的 `selfUpdatable` 仅作占位（固定 `false`），使同提交重试上传保持确定性；首次提交提升时对照线上 `Platform Release Manifest` 计算 `selfUpdatable`，将结果与 Build ID 一起写入 `promoted.json`，重试沿用同一组发布事实。
- 候选 fragment 与最终发布 fragment / Platform Release Manifest 保持严格隔离校验（`validateCandidateFragment` 只接受 `candidates/<version>/<buildId>/<platform>/...`，`validatePlatformFragment` 与 `validatePlatformManifest` 只接受 `<version>/<platform>/...`），防止候选 URL 泄漏到公开清单。
- `mirror` 从候选产物下载并校验后，推送到大陆镜像的 `<version>/<buildId>/<fileName>`，并将记录写入 `candidates/<version>/<buildId>/<platform>/mirror/mainland.json`。因为所有客户端与官网均直接读取 manifest 中的 `mainlandUrl`，同一版本新提交重编推到新 `<buildId>` 目录不会与镜像主机 `rrsync -no-overwrite` 冲突，且 `promote` 无需搬移镜像文件。
- `promote` 成为唯一的定稿动作：
  1. 对目标平台（双平台 `promote` 为两个 lockstep 平台）执行全部前置校验（候选产物、分片、Android 签名证书、镜像记录、防回滚、mod 入口预检、`mergeReleaseManifest` 预检），任意失败零写入。
  2. 通过 `putImmutable` 写入一次写入提交点 `candidates/<version>/<platform>/promoted.json`，先锁定本次提升选中的 `buildId`，阻止并发 `promote` 交错拷贝以及竞态 `upload` / `mirror`。
  3. 通过 R2 S3 `CopyObject`（`x-amz-copy-source` + `x-amz-metadata-directive: COPY` + `cf-copy-destination-if-none-match: *`，并解析 200 响应 XML 拒绝 `<Error>`）将候选对象零流量、服务端复制到最终不可变路径 `<version>/<platform>/...`，再写入最终 `.sig`、最终镜像记录与最终 `fragment`，最后按原有 ETag CAS 顺序更新 `latest/<platform>.json`、`latest/mod/<platform>.json` 与 `latest.json`。
  4. 中途崩溃重试时，`promote` 优先读取 `promoted.json` 续传同一 `buildId`；已提升后再次执行 `promote` 仅对照已发布的 `<version>/<platform>/...` 做幂等确认，若显式 `--build` 与已发布/已提交的提交不一致则拒绝。

### 2. 允许同一产品版本的各平台来自不同 Git commit

- 移除 `upload` 与 `promote` 中的跨平台同提交强制检查（原 `assertSameCommitAcrossPlatforms` 与 `mergeReleaseManifest` 的提交一致断言）。某个平台因本平台构建输入（如 macOS native 锁文件）或单端修复在新提交重编时，其他尚未提升且未受影响的平台可直接沿用原有候选构建，不必重编全端。
- 每个 `Platform Release Manifest`（`latest/<platform>.json` 与 `latest/mod/<platform>.json`）继续保留单一的顶层 `gitCommit`，保持每个平台构建到具体提交的完整可追溯性。
- 双平台 `Release Manifest`（`latest.json`）在两个 lockstep 平台提交相同时继续输出顶层 `gitCommit`（与既有共享样例逐字节一致）；当两个平台提交不同时，省略顶层 `gitCommit`，改为输出 `gitCommits: { "windows-x86_64": <commit>, "darwin-aarch64": <commit> }`。`promoteRelease` 确认已发布 `latest.json` 并拆分单平台清单时，按平台还原各自的 `gitCommit`。

## 否决的方案

- **公开清单 URL 直接指向 `candidates/<version>/<buildId>/...` 或 `/<version>/<buildId>/...`（跳过 `CopyObject`）**：现网已安装的 Android App（`PlatformManifest.java` `Artifact.exact`）精确校验 `managedPayload.url` 与 `chunkIndex.url` 必须等于 `/<version>/android-aarch64/managed/<source>/...`，直接改公开 URL 会令所有现网 Android 用户无法更新，必须经历跨版本两阶段迁移。
- **使用 SemVer `version+build` 作为对外 `version`**：现网 Android `StrictJson.VERSION`、Mod Updater 三段版本校验以及 Tauri SemVer 优先级规则均不支持用 `+build` 触发或兼容更新。
- **在 `promote` 后允许新候选覆盖已发布版本号**：破坏已安装用户的升级判定、回滚保护与线上版本排障语义。

## 代价与后续

- `promote` 增加一次同桶服务端 `CopyObject` 阶段及 `candidates/<version>/<platform>/promoted.json` 协调对象。
- 废弃的候选构建留在 R2 `installer/candidates/` 前缀与大陆镜像对应 `<version>/<buildId>/` 目录中；建议为 R2 公开桶的 `installer/candidates/` 配置生命周期规则（例如 14–30 天自动过期），不影响已固化到 `<version>/` 的正式发布。
- 同一提交上若因非确定性签名导致半截上传失败再重跑，仍会命中该 `buildId` 下的不可变冲突，需新提交换取新的 `buildId`（或清理未提交的候选）。

## 修订的记录

- [ADR 0001](0001-product-release-promotion.md)：放宽“双平台必须来自相同提交”与“`upload` 直接写死 `<version>/`”的约束；已 `promote` 版本的 `<version>/` 不可变、ETag 条件写与修复已发布产物必须升版本号保持不变。
- [ADR 0002](0002-mainland-mirror-check.md)：大陆镜像路径改为 `<version>/<buildId>/<fileName>`，候选镜像记录在 `promote` 前位于 `candidates/`，`promoted.json` 写入后即禁止修改。
- [ADR 0003](0003-per-platform-release-promotion.md)：解除“一个版本号只对应一个提交”；`latest.json` 在双平台版本一致即可推进，提交不同时记录 `gitCommits`。
- [ADR 0012](0012-android-app.md)：解除 Android 与桌面同提交约束；Android App APK 与公开清单 URL 契约不变。
