# BazaarPlusPlus for iOS

App 启动后直接横屏进入 Unity。本地 Mac 游戏、iOS 引擎资源和可选模组在构建时合并进签名包。游戏会话、PlayerPrefs 和模组数据仍由原来的沙盒保存。游戏登录由游戏和模组处理。

## 首次构建

需要 Apple Silicon Mac、Xcode、Unity 6000.3.27f2（含 iOS Build Support）、Python 3.11+、FFmpeg（含 libvpx）、.NET 10、CMake、autoconf、automake 和 GNU libtool。在本目录执行以下命令。

```sh
python3 -m venv ~/.cache/bpp-ios/astc-venv
~/.cache/bpp-ios/astc-venv/bin/python -m pip install -r tools/requirements-astc.txt
python3 runtime/mono/bootstrap.py
bash runtime/mono/build.sh host-aot
bash runtime/mono/build.sh simulator-aot
bash runtime/mono/build.sh device
python3 runtime/engine/export.py simulator
python3 runtime/engine/export.py device
```

默认读取 `~/Library/Application Support/Steam/steamapps/common/The Bazaar/TheBazaar.app`。用 `--game-app` 或 `BPP_IOS_GAME_APP` 指定其他副本。构建从本地游戏读取完整版本号，适配 FMODUnity 后按 [AOT 清单](tools/mono_aot.py) 编译最终打包的托管程序集。游戏更新后请做一次完整构建。

将 FMOD for Unity 2.02.33 放到 `build/vendor/fmodstudio20233.unitypackage`。缺包时可以加 `--fmod-stub` 做静音演示。静音模式仅提供启动所需的句柄和空操作，无法验证音频功能。包存在时始终校验并使用真实库。

```sh
python3 tools/build.py simulator
cp app/Signing.example.xcconfig app/Signing.local.xcconfig
# 在本地配置里填入开发团队 ID，再构建真机版本。
python3 tools/build.py device
```

真机自动签名需要 Apple Development 身份和支持 Push Notifications（`aps-environment`）、Increased Memory Limit、Extended Virtual Addressing 的描述文件。仅验证编译和链接可加 `--unsigned`。产物位于 `build/ios/<target>/app-derived/Build/Products/Release-<sdk>/BazaarPlusPlus.app`。首次构建后可直接打开 `app/BazaarPlusPlus.xcodeproj` 调试。Xcode 会把 `PrivacyInfo.xcprivacy` 复制进应用。真机包解压后的大小上限为 3.85 GB。

## 侧载与 TestFlight

`just ios::ipa` 把已签名的真机包压成侧载用的 IPA，保留现有签名。`just ios::testflight` 会构建并签名归档，校验通过后默认上传到 App Store Connect。只想检查归档时加 `--archive-only`。请只上传有权分发的内容。

后台归档和上传可用 App Store Connect API Key，无需访问 Xcode 登录账户的钥匙串。脚本按以下顺序选用第一组有配置的凭据，缺项时在构建前报错，不跨组补齐。未配置时使用 Xcode 已登录的账户。可用 `--use-xcode-account` 忽略自动配置，不能与 `--auth-key-*` 同用。

1. 命令行 `--auth-key-id`、`--auth-key-issuer-id`、`--auth-key-path`。
2. 环境变量 `APPLE_API_KEY`、`APPLE_API_ISSUER`、`APPLE_API_KEY_PATH`。
3. `BPP_SIGNING_SECRETS_DIR` 下的 `apple-api-key`、`apple-api-issuer`、`apple-api-key-path`，私钥默认在该目录的 `AuthKey_<key_id>.p8`。
4. `BPP_CONFIG_HOME`（默认 `~/.config/bazaarplusplus`）下 `config.toml` 的 `[signing]`，字段与环境变量同名，私钥默认在 `keys/AuthKey_<key_id>.p8`。

TestFlight 的短版本（`CFBundleShortVersionString`）固定为 `6.8.0`，内嵌模组仍跟随仓库根目录的 `VERSION`。更改短版本会触发 Apple 外部测试复审，因此通过 `--short-version` 或 `BPP_IOS_SHORT_VERSION` 指定其他版本时，必须同时传入 `--allow-short-version-change`。

构建号（`CFBundleVersion`）默认为 `<gameBuild>.<modCode>[.<revision>]`。游戏版本 `1.0.13639-prod` 取末段 `13639`，模组版本 `6.9.2` 按 `主版本 × 10000 + 次版本 × 100 + 补丁号` 编为 `60902`，得到 `13639.60902`。主版本从 1 起，次版本和补丁号各为 0–99。同一游戏和模组版本再次上传时，从 `--revision 1` 开始递增，首次修订为 `13639.60902.1`。

```sh
just ios::testflight --archive-only
just ios::testflight --revision 1
just ios::testflight --archive-only --short-version 10.0.0 --allow-short-version-change
```

手动指定构建号可用 `--build-number` 或 `BPP_IOS_BUILD_NUMBER`，两者都不能与 `--revision` 同用。TestFlight 构建号限一至三段非负整数，各段不能有前导零，含点最多 18 个字符。两个版本字段均以命令行参数优先，其次是环境变量。普通本地构建的短版本和构建号仍分别默认取根目录的 `VERSION` 和游戏构建号。

默认从 `app/Signing.local.xcconfig` 读取团队 ID，用 `--team-id` 覆盖。归档默认写到 `build/testflight/`，用 `--out-dir` 改路径。仅改版本或签名时可加 `--skip-build`，沿用上次真机构建的 UnityFramework、dSYM 和 GameData。要更换游戏、模组或 AOT 模式，请去掉该选项后完整构建。

## 游戏资源

两端构建默认用 0.2 秒的黑色视频替换桌面预告片，保留 Addressables 引用和 VideoClip。`tools/transcode-astc.py` 按 `v4-vram-mobile` 策略分档转码 ASTC，对符合条件的单 mip 贴图做 2× 降采样。`tools/dedup_sharedassets.py` 将 SpriteAtlas 中与 `sharedassets0.assets` 相同的贴图改为引用共享资源。缓存位于 `~/.cache/bpp-ios/astc-v1`，可用 `BPP_IOS_ASTC_CACHE` 改路径。转码脚本、编码依赖清单或游戏配置发生变化时，缓存自动失效。

`tools/build.py` 和 `tools/stage-bundled-game.py` 都支持 `--no-astc` 保留原贴图、`--no-strip-trailers`（或 `BPP_IOS_KEEP_TRAILERS=1`）保留视频，以及 `--preview-plans-seed <path>` 预置 `Data/Raw/bpp-preview-plans.json`。两项优化都关闭时可跳过 Python 虚拟环境。启动应用时设置 `BPP_FRAME_STATS=1`，每五秒输出一次 bcdec 累计调用次数和耗时，每次解码一个 mip 计一次。

## 替换模组

`--mod-dir` 接收一个扁平目录，包含带有 iOS 入口的 BazaarPlusPlus.dll、它依赖的 DLL 和可选的 BazaarPlusPlus.Ios.Helper.dll。默认从源码编译 helper。检测到模组后，构建脚本从仓库内安装器的 macOS BepInEx/core 目录自动补齐 HarmonyX、Cecil、MonoMod 等运行库。游戏自带的托管依赖优先，UnityEngine 与 FMODUnity 使用 iOS 版本。模组缺席时仍可构建，游戏内的直接登录补丁也会缺席。

```sh
MOD_DIR=../bazaarplusplus-mod/src/BazaarPlusPlus/bin/Release/netstandard2.1
python3 tools/build.py simulator --mod-dir "$MOD_DIR"
python3 tools/build.py device --mod-dir "$MOD_DIR" --unsigned
```

普通构建加 `--aot-mod` 或设置 `BPP_IOS_AOT_MOD=1` 可额外编译模组和 iOS helper。TestFlight 默认启用此项，可用 `--no-aot-mod` 关闭。两种构建都接受 `--mod-dir` 和 `--game-app`。

`--app-only` 会重新暂存内容并复用 UnityFramework，要求 AOT 模式、已编译程序集及其依赖、排除清单和音频模式保持不变。两端通过 APFS 写时复制快速装包，无需访问宿主机上的游戏目录。只准备资源可运行 `python3 tools/stage-bundled-game.py simulator --mod-dir "$MOD_DIR"`。

运行 `just ios::check` 和 `just ios::test` 验证补丁和打包逻辑。构建后用 `just ios::audit-simulator` 和 `just ios::audit-device` 检查应用内的 Unity 注册清单、模组版本和补丁类型、FMOD 适配器及原生导出。静态检查无法确认补丁是否在运行时生效。架构和设备限制见 [架构](docs/architecture.md) 与 [静态运行时](docs/static-runtime.md)。构建产物含本机游戏文件，仅供本地验证，请勿提交。
