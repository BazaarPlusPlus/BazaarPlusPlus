# 7.0.0 切换到 V7，导入 V6 本地历史并保留账号

7.0.0 的 Data Root、本地数据库、Bundle、Mod API 和 metrics 一起切换到 V7。本文取代 [ADR 0006](0006-v6-data-root.md) 中关于跨代导入和旧版本维护的决定。

## 本地历史

mod 只写新的 Data Root `BazaarPlusPlusV7/`。`BazaarPlusPlusV6/` 成为 Legacy Root，V7 mod 中只有迁移代码可以读取它。首次启动时，mod 在打开 V7 库之前一次性导入 V6 本地历史，不修改或删除 V6 数据。安装器仍按 [installer ADR 0008](../../bazaarplusplus-installer/docs/adr/0008-legacy-data-roots-and-v5-import.md) 管理旧目录。

ADR 0006 否决过由 mod 首次启动时导入 V5，改由安装器导入。这次改由 mod 导入，原因有三点。

- Android 和 iOS 用户也有 V6 数据，但这两个平台没有安装器。
- 旧代码只保留到 7.0.x。所有 V6 → V7 迁移代码都放在仓库根目录的 `bazaarplusplus-v6-migration/` 下，`local/` 负责本地导入，`server/` 负责服务端账号迁移。[#1736](https://github.com/BazaarPlusPlus/BazaarPlusPlus/issues/1736) 要求在 7.1.0 之前删除整个目录，否则发布检查失败。
- [#1735](https://github.com/BazaarPlusPlus/BazaarPlusPlus/issues/1735) 要求隔离导入失败。先写到临时位置，校验通过后再提交。失败时回滚，mod 仍正常启动，下次启动重试。成功后记录标记，不再重复导入。

## 服务端

V7 使用全新的 Worker、D1、R2 和域名。只迁移 BPP 账号及其绑定的游戏账号身份，其余 V7 数据从空开始。对局评测库 `REVIEWS_DB` 不分版本，V6 和 V7 继续共用。

## 6.x 存档

V6 后端冻结，继续为尚未升级的 6.x 用户提供服务，等流量消退后再下线。`6.x` 分支只接必要的热修。7.0.0 在所有平台发布后，该分支只留作存档。
