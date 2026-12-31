<div align="center">

<img src="bazaarplusplus-installer/src-tauri/icons/icon.png" alt="BazaarPlusPlus" width="128" height="128" />

# BazaarPlusPlus

**因热爱而生** · 为 [《The Bazaar》](https://www.playthebazaar.com) 打造的游戏内模组：Windows、macOS、Android 与 iOS

[English](README_en.md) · [官网](https://bazaarplusplus.com) · [下载](https://bazaarplusplus.com/download) · [使用教程](https://bazaarplusplus.com/tutorial) · [Release Notes](https://github.com/BazaarPlusPlus/BazaarPlusPlus/releases) · [Ko-fi](https://ko-fi.com/cauyxy)

[![Version](https://img.shields.io/badge/version-6.9.3-6dd9a0?style=flat-square)](https://bazaarplusplus.com)
[![License](https://img.shields.io/badge/license-MIT-e8c87a?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Android%20%7C%20iOS-c1875a?style=flat-square)](https://bazaarplusplus.com/download)

</div>

---

BazaarPlusPlus 不改变游戏平衡，只做信息增强与记录：卡牌图鉴、十胜阵容推荐、对局历史与战斗回放、附魔 / 升级预览、战斗状态栏等。

## 下载与安装

到 [下载页](https://bazaarplusplus.com/download) 获取对应平台的安装包，详细步骤见 [使用教程](https://bazaarplusplus.com/tutorial)。

- **Windows / macOS**：关闭游戏后运行安装器，再启动一次游戏；主菜单出现「卡牌图鉴」按钮即安装成功。安装器同时负责修复、卸载和更新。
- **Android（实验版）**：先安装官方版 The Bazaar，再安装 BazaarPlusPlus 的 APK（arm64，Android 10+），从 BazaarPlusPlus 启动游戏。问题反馈：QQ 群 1083470305 或 [Issues](https://github.com/BazaarPlusPlus/BazaarPlusPlus/issues)。
- **iOS（测试版）**：支持 iPhone 与 iPad（iOS 15+），用 Safari 打开 [TestFlight 链接](https://testflight.apple.com/join/3bpgrYy6) 参与测试或本地构建（详见 [`bazaarplusplus-ios/`](bazaarplusplus-ios/)）。问题反馈：QQ 群 1083470305 或 [Issues](https://github.com/BazaarPlusPlus/BazaarPlusPlus/issues)。
- **Linux / Steam Proton（非官方社区版）**：社区维护，见 [yceachan/BazaarPlusPlus](https://github.com/yceachan/BazaarPlusPlus/releases)。问题请到该 fork 的 [Issues](https://github.com/yceachan/BazaarPlusPlus/issues) 反馈。

## 功能

桌面版包括 Windows 和 macOS。✅ 支持　— 不支持

| 功能                   | 桌面版 | Android | iOS |
| ---------------------- | :----: | :-----: | :-: |
| 卡牌图鉴与十胜阵容推荐 |   ✅   |   ✅    | ✅  |
| 对局历史、收藏与笔记   |   ✅   |   ✅    | ✅  |
| 战斗回放与幽灵对战     |   ✅   |   ✅    | ✅  |
| 战斗状态栏与速度控制   |   ✅   |   ✅    | ✅  |
| 附魔、升级与详细预览   |   ✅   |   ✅    | ✅  |
| 游戏内语音字幕         |   ✅   |   ✅    | ✅  |
| 回放录像               |   ✅   |    —    |  —  |
| 终局自动截图           |   ✅   |   ✅    | ✅  |
| OBS 直播叠层           |   ✅   |    —    |  —  |

- **后台上传与官网**：非对局时后台上传对局与回放，支撑幽灵对战和官网[英雄统计](https://bazaarplusplus.com/heroes)；官网另提供[游戏图鉴](https://bazaarplusplus.com/codex)。移除账号与昵称后的对战数据可能保存更久，用于统计与分析。
- **BPP 账号与复盘**：绑定后可在官网查看最近 8 天的排位局与遭遇选择复盘，并按需生成 30 天有效的公开分享链接；对局数据随上传记录到期一并删除，称号与成就永久保留。
- 完整功能与平台差异见[使用教程](https://bazaarplusplus.com/tutorial)。

## 开发

| 目录                                                     | 内容                                                                                                                                                                     |
| -------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| [`bazaarplusplus-mod/`](bazaarplusplus-mod/)             | 游戏内模组：共享 Core、桌面 BepInEx Host、Android LemonLoader Host、iOS Mono Host                                                                                        |
| [`bazaarplusplus-installer/`](bazaarplusplus-installer/) | 桌面安装器（Tauri 2 + React）                                                                                                                                            |
| [`bazaarplusplus-android/`](bazaarplusplus-android/)     | Android App：启动官方游戏并加载模组                                                                                                                                      |
| [`bazaarplusplus-ios/`](bazaarplusplus-ios/)             | iOS App：在 iPhone 与 iPad 上运行游戏并加载模组                                                                                                                          |
| [`bazaarplusplus-server/`](bazaarplusplus-server/)       | Cloudflare Worker：Bundle 上传、Ghost 发现、BazaarDB 投递、BPP 账号与云端战绩                                                                                            |
| [`bazaarplusplus-bot/`](bazaarplusplus-bot/)             | QQ 群命令、账号绑定与战绩图片                                                                                                                                            |
| [`bazaarplusplus-analyzer/`](bazaarplusplus-analyzer/)   | 把 Bundle 汇总成英雄与阵容快照                                                                                                                                           |
| [`bazaarplusplus-site/`](bazaarplusplus-site/)           | [官网](https://bazaarplusplus.com)（下载、图鉴、英雄统计与云端战绩）                                                                                                     |
| 共享包与发布                                             | UI Kit（[`packages/ui/`](packages/ui/)、[`bazaarplusplus-ui-docs/`](bazaarplusplus-ui-docs/)）、对局投影（[`packages/runs/`](packages/runs/)）、设计规范（[`design/`](design/)）、版本与发布（[`VERSION`](VERSION)、[`release/`](release/)） |

```bash
just setup    # 本地配置、锁定依赖、Git hooks
just doctor   # 列出本机还缺什么
just          # 按项目分组列出全部命令
```

工具链、游戏程序集和 Android 冒烟见 [开发命令](docs/development.md)，发版见 [产品发布](docs/release.md)，视觉规范见 [视觉规范](docs/design.md)；跨项目术语见 [`GLOSSARY.md`](GLOSSARY.md)，跨项目决策记录见 [`docs/adr/`](docs/adr/)，跨项目约定见 [`AGENTS.md`](AGENTS.md)。

> [!IMPORTANT]
> 基于本项目进行二次开发时，请遵循《The Bazaar》官方 [Mod Policy](https://www.playthebazaar.com/mod-policy)。

## 致谢

灵感来源 [BazaarHelper](https://github.com/Duangi/BazaarHelper)、[BazaarPlannerMod](https://github.com/oceanseth/BazaarPlannerMod)；数据来源 [bazaardb.gg](https://bazaardb.gg)；运行依赖 [BepInEx](https://github.com/BepInEx/BepInEx)、[LemonLoader](https://github.com/LemonLoader)（基于 [MelonLoader](https://github.com/LavaGang/MelonLoader)）、[Harmony](https://github.com/pardeike/Harmony)、[Tauri](https://tauri.app)、[FFmpeg](https://ffmpeg.org) 等。

感谢所有[支持者](https://bazaarplusplus.com/support)。如果愿意支持项目持续维护，可以前往 [Ko-fi](https://ko-fi.com/cauyxy)。

## License

代码采用 [MIT License](LICENSE) 开源；`BazaarPlusPlus`、`Bazaar++`、`BPP` 名称及 Logo / 应用图标等品牌资产不受 MIT 许可覆盖，使用规则见 [商标与品牌使用规范](TRADEMARKS.md)。
