# ADR 0007：先在网站注册的 BPP 账号与绑定码

状态：已接受
日期：2026-11-24（2026-12-17 改写为当前决定，含 #1347 的旧版身份）

## 背景

BPP 账号让玩家在 bazaarplusplus.com 上看自己的战绩（[ADR 0008](0008-records-from-bundles.md)）。账号要证明玩家拥有某个游戏账号，但 Mod 不保存账号状态，服务端也不保存官方游戏令牌。

## 决策

1. **账号在网站创建**：BPP 账号是“邮箱 + 密码”（`bpp_accounts.account_id` 为随机 UUID）。注册与重置密码都发 6 位邮件验证码（`bpp_email_challenges`，`purpose` 为 `register` 或 `reset`）。密码用 WebCrypto 的 PBKDF2-HMAC-SHA256 存储。未知邮箱的登录也对一个固定的假哈希做一次 PBKDF2，耗时与错误码都和密码错误相同。登录另有按规范化邮箱计数的限流 `LOGIN_EMAIL_RATE_LIMITER`。重置密码会结束该账号的所有网页会话。参数和错误码见 [API 参考](../api-reference.md#bpp-account-routes)。
2. **绑定码连接游戏账号**：网站为账号生成 8 位**绑定码**，每个账号同时只有一个，D1 只存 `HMAC(ACCOUNT_CODE_SECRET, 码)`。玩家在 Mod 里输入它，Mod 带上官方游戏令牌调用 `POST /account/bind`。服务端用写死的官方只读接口校验令牌（旧版 `enter.playthebazaar.com`，或 Bazaar.Sdk 的 `api.playthebazaar.com`），校验后立即丢弃令牌。然后一个 D1 batch 写入 `game_account_id` 并删除绑定码，两条语句都以“码仍有效”为条件。游戏账号已绑到别的 BPP 账号时返回 `game_account_already_bound`，绑定码不消耗。Mod 不保存链接状态，只有网站显示它。
3. **旧版 UUID 升级为 Bazaar.Sdk ID**：链接到旧版 UUID 的账号可以再生成绑定码，用 Bazaar.Sdk 令牌把主 `game_account_id` 换成校验过的 `int64` ID。旧 UUID 写入 `bpp_account_game_identities`，仍属于这个账号，所以它以前上传的 Bundle 仍算战绩。一个游戏账号 ID 在 `bpp_accounts.game_account_id` 与 `bpp_account_game_identities` 两张表中全局唯一，由迁移 `0009_game_account_identities.sql` 的触发器保证。并发绑定冲突时 batch 整体回滚，绑定码保留。
4. **解绑与注销**：`POST /api/unlink` 断开游戏账号，删除保留的旧身份和绑定码，网页会话保留。`POST /api/account/delete` 需要密码，删除账号及其会话、绑定码、旧身份和验证码记录。两者都不删除 Bundle：Bundle 按 [ADR 0002](0002-d1-retention.md) 过期。
5. **网站入口隔离**：网站路由只经站点同源 `/api/*` 转发到 Worker 的 `WebApi` 入口，`mod-api-v6.bazaarplusplus.com` 不暴露它们。理由、`Origin` 检查和会话 cookie 见站点的 [ADR 0003](../../../bazaarplusplus-site/docs/adr/0003-same-origin-account-api.md)。
6. **Turnstile 拦截机器人**：注册发码、登录、重置发码三个入口要求 Cloudflare Turnstile 令牌。服务端在按客户端限流之后、任何 D1 查询与发信之前调用 siteverify 校验，并要求令牌的 `hostname` 与请求的主机一致。确认步骤、绑定码、解绑、注销与 Mod API 不需要令牌。选 Turnstile 而不是 reCAPTCHA：很多中国大陆玩家打不开 reCAPTCHA；Turnstile 免费，而且和站点、服务端在同一个 Cloudflare 账号里。siteverify 不可用时返回可重试的 `captcha_unavailable`，缺少密钥时返回 `internal_error`，两种情况都不放行。

## 替代方案

- **从 Mod 开始的账号（原 ADR 0006）**：玩家在游戏里填邮箱、收邮件验证码，服务端校验游戏令牌后签发设备令牌（`bppd_` 前缀，D1 只存哈希）。`POST /bundles` 与 `GET /ghost-battles` 带设备令牌做影子鉴权，只记录 `match` / `mismatch`，不改变响应。带有效令牌的上传在同一 D1 batch 中写入长期保存的 `run_summaries`，该表不引用 `bundles`，所以不随 15 天清理删除。网站只能用邮件验证码登录。没有采用：账号与游戏账号一对一且不可分开，没有密码，网站上看不到一局的过程；设备令牌、影子鉴权和 Mod 里的令牌存储都要维护。上线时生产 D1 的账号表都是空的，Mod 的账号界面也没有发布，所以直接替换，不留兼容分支。

## 后果

- 网站是账号的入口：注册、登录、重置密码、生成绑定码、看战绩。Mod 只剩“输入绑定码”。
- 一个 BPP 账号有一个主游戏账号 ID，可另有保留的旧版 UUID；战绩按全部这些 ID 读取。
- 删除了 `/account/bind/start`、`/account/bind/confirm`、`/api/login/start`、`/api/login/confirm`、`/api/unbind` 与错误码 `email_already_bound`。
