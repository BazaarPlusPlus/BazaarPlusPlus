# 架构

## 构建

`tools/build.py` 先调用 `tools/stage-bundled-game.py`。它从 Mac 游戏的 Data 复制关卡、资源和托管 DLL，使用 iOS 导出的 Resources、boot.config 和引擎 DLL，把 StreamingAssets 复制为 Raw。FMOD 适配器在副本上核对方法签名并写入静态插件入口。模组和 helper 的入口来自 `runtime/helper/entrypoints.json`，仅为存在的程序集注册一次。Mac 的 Apple.Core 和 GameKit 初始化依赖桌面原生插件，打包时跳过这两组回调，保留程序集供其他类型引用。

完整构建按 `tools/mono_aot.py` 的清单为打包后的托管程序集生成 ARM64 AOT 模块和注册表。元数据工具读取实际 P/Invoke 列表，生成离线 Steamworks 空实现。初始化成功，用户保持离线，没有票据、回调或请求。静音构建还生成 FMOD 空实现。正常构建使用经过校验的原生音频库。

`tools/generate-xcodeproj.py` 生成宿主工程。Xcode 在签名前执行 `tools/package-app.py`，把 GameData、Mono 配置和许可文件打进应用。模拟器额外重定向 Burst 和修补 UnityRuntime。真机在链接前由 `runtime/engine/prepare-device.py` 处理引擎归档。

## 版本与分发

`tools/app_metadata.py` 统一解析 `--short-version` 和 `--build-number`，命令行优先于 `BPP_IOS_SHORT_VERSION` 和 `BPP_IOS_BUILD_NUMBER`，普通构建默认用根目录的 `VERSION` 和暂存游戏的构建号。`tools/testflight.py` 默认固定短版本为 `6.8.0`，根据暂存游戏和根目录的模组版本生成 `<gameBuild>.<modCode>[.<revision>]`。构建和归档把这两个值同时传给 Xcode 的 `MARKETING_VERSION`、`CURRENT_PROJECT_VERSION` 和打包脚本。应用另存完整版本号 `BPPGameVersion` 供引擎读取。

`just ios::ipa` 只压缩已签名的真机应用供侧载。`just ios::testflight` 默认加 `--aot-mod` 编译模组和 helper，再由 Xcode 自动签名并归档 Release arm64 真机应用。`--skip-build` 直接复用上次的真机资源和框架。

`tools/testflight.py` 将 UnityFramework 的 dSYM 复制进归档并比对 UUID。上传前还要核对签名、`device.entitlements` 要求的权限、3.85 GB 真机包上限和 `PrivacyInfo.xcprivacy` 的 API 使用理由。归档 `ApplicationProperties` 和应用 `Info.plist` 都必须匹配解析出的两个版本字段。`--archive-only` 到此结束。默认导出流程将应用和符号上传到 App Store Connect，并关闭 Xcode 自动调整版本号的选项。

## 启动

`app/Host/main.mm` 在场景首次激活时设置 BPP_GAME_ROOT，向 Unity 暴露游戏完整版本号并调用 runEmbeddedWithArgc。导出工程的 UnityDataBundleDir 指向应用包内的 GameData。UnityDocumentsDir 沿用系统的 Documents。保持 bundle ID 不变才能在覆盖安装时保留已有数据。

游戏和模组共用一个 Mono domain。模组入口 BazaarPlusPlus.Host.Ios.IosEntry.Start 在第一个场景加载前运行。HarmonyX 的解释器跳转由 Mono 补丁 0008 提供。游戏和模组通过引擎里的静态 SQLite 访问各自的数据。

## 托管 HTTPS

引擎注册 UnityTLS 接口后，游戏自带的 System.dll 默认优先使用 UnityTLS。这个组合在 iOS 上握手失败，日志为 `UNITYTLS_INTERNAL_ERROR` 和 `UNITYTLS_X509VERIFY_NOT_DONE`。桥接层在创建 Mono 域前设置 `MONO_TLS_PROVIDER=apple`，让默认的 HttpClient 和 SslStream 通过 Apple Secure Transport 建立连接，由 SecTrust 校验服务端证书和主机名。UnityWebRequest 保持原有实现。

用 `BPP_SELFTEST=1` 启动可检查日志中的 `selftest TLS ok provider=apple-tls`。设置 `BPP_TLS_PROBE_URL` 为公开 HTTPS 地址还会通过默认 HttpClient 请求一次，记录 HTTP 状态或异常。请勿将带有凭据的地址传给探针。
