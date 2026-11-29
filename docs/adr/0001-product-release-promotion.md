# 产品版本与完整发布提升

mod 是 installer 的 Payload，不是独立发布的产品。采用根目录单一产品版本和共同 Payload Inventory，但保留 schema、ABI、用户数据格式及已安装版本的独立语义；清单共享不能扩大卸载权限，也不能合并 runtime catalog、Release Manifest 和 Build Seed Fetch 的生命周期。

两个平台允许独立构建、上传，但必须来自相同产品版本和 Git 提交，完整校验后才提升 latest。版本路径不可变，latest 使用 R2 S3 的 ETag 条件写。拒绝“某个平台上传后顺手更新 latest”和无条件覆写：前者会暴露半个版本，后者可能让较慢的旧发布覆盖新发布。代价是需要双平台协调与 S3 凭据，并且修复已发布产物必须增加产品版本。

本地准备与 installer 打包共用锁；来源记录绑定输入和 unsigned 产出，正式签名后的分发 hash 另行记录。这保留 mod 负责 native 生产、installer 负责正式签名的既有决定。

2026-10-04 注：[ADR 0004](0004-pinned-game-assembly-snapshots.md) 之后，"每个平台需要一台装了游戏的专用主机和它的凭据"这一前提消失，`prepare`、`build`、`upload` 在托管 runner 上运行；本记录的决定（单一产品版本、版本目录不可变、ETag 条件写、双平台同版本同提交、准备与打包共用锁）不变。

2026-10-22 注：[ADR 0010](0010-android-release-platform.md) 之后，发布产物不再只含 BPP 自己的字节：Android Release APK 在与发行商的合作授权下含游戏二进制。本记录的决定不变；双平台同版本同提交的要求由 ADR 0003 与 ADR 0010 限定在 lockstep 平台。

2026-11-01 注：[ADR 0012](0012-android-app.md) 取代 ADR 0010。Android 发布产物不再含游戏二进制：Android App APK 只含 BPP 的运行时，用户自己安装官方游戏。interop 包是由游戏生成的派生物，在合作授权下放进公开桶。本记录的决定不变。

2026-11-30 修订：[ADR 0027](0027-candidate-builds-and-per-platform-commits.md) 将未 `promote` 前的上传隔离到按 12 位短提交哈希寻址的候选构建区 `candidates/<version>/<buildId>/`，并在 `promote` 时通过 R2 `CopyObject` 固化到不可变的 `<version>/` 目录，同时允许同一产品版本的各平台来自不同 Git commit。已提升版本的 `<version>/` 不可变性、ETag 条件写、单一 `VERSION` 与“修复已发布产物必须升版本号”保持不变。
