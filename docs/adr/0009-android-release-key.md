# Android App 与 interop 声明用一把永不轮换的 BPP 发布密钥签名

Android 只允许签名证书相同的 APK 覆盖安装。BPP 的 Android App（[ADR 0012](0012-android-app.md)）由 BPP 自己签名和分发。每个新版本都要能直接覆盖已装的版本，不丢游戏存储与 Data Root。这只在每个版本都用同一把密钥签名时成立。

## 决定

- BPP 只有一把 Android 发布密钥。它是一个 PKCS12 keystore，签两样东西：Android App 的 APK，以及 interop 声明（SHA256withRSA，见 ADR 0012）。所以密钥必须是 RSA。
- 本地文件是配置目录下的 `keys/android-release.p12`。GitHub 上放在 `release` 环境。secret 的名字与本地来源只由 `release/github-secrets.json` 记录，`just secrets-sync` 负责推送。
- 签名只在 `release::build android` 里进行，用 Android SDK build-tools 的 `apksigner`。密码只经文件传给 `apksigner`，不出现在命令行或日志里。
- 这把密钥**永不轮换**。换密钥等于让每个已安装的用户卸载重装，并丢掉 App 里的游戏登录状态与本地数据。APK 签名方案 v3 的密钥轮换也避不开：它要用旧密钥签发轮换证明，旧密钥丢失时做不到，泄露时持有旧密钥的人同样能签发。
- 离线备份是发版的前置条件。keystore 与密码各自至少有一份脱离开发机和 GitHub 的离线副本，并确认能用 `keytool -list` 从副本打开。没有这份备份，不执行 `release::upload android`。
- 参数按永久使用来定：RSA 4096，证书有效期 50 年。
- 不建第二把"备用"密钥，也不按渠道分钥。每多一把，就多一种用户无法覆盖安装的路径。
- 2026-11-01 换过一次密钥。那时 Android App 是新包名，还没有用户装过，换密钥的代价是零。旧密钥只签过已退役的注入版 APK，不再用于任何发布。

### 两层签名检查

`upload` 与 `promote --platform android` 都检查 Android App APK 的签名证书（`release/android/android-publish.ts` 的 `assertAndroidSigner`）：

- 第一层：证书必须等于发布代码钉住的 `ANDROID_RELEASE_SIGNER_SHA256`。Android App 内置的发布证书也由测试钉到同一个值。
- 第二层：已提升的平台清单里，`app.signerSha256` 必须与新 APK 的证书相同。

误签的 APK 在用户装上之前就会被拦下。

## 否决的方案

- **每个游戏版本或每年换一把新密钥。** 每次都让所有已安装用户卸载重装。
- **用 Google Play App Signing 托管密钥。** BPP 的 Android App 不经 Play 分发。
- **只把密钥放在 GitHub secret 里，不留本地副本。** GitHub 的 secret 不能读回，等于没有备份。

## 代价

- 这把密钥是全体 Android 用户的单点。丢失时，所有用户只能卸载重装；泄露时，任何人都能签出可以覆盖 BPP 版的 APK。
- 备份与保密完全靠流程。密钥只存在于配置目录、`release` 环境与发版 job 的临时目录里（`release.yml` 在 job 结束时删除暂存目录），不进仓库，也不进 Actions 产物。丢失后没有技术手段能补救。
- interop 声明也用这把密钥签名，所以 `release::build android` 每次都要用到它。
