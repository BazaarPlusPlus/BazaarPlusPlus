# BazaarPlusPlus

面向《The Bazaar》的模组，桌面版通过 BepInEx 加载，Android 版通过 LemonLoader 加载，两者共享 Core。它不改变游戏平衡，只做信息增强与记录：战斗界面增强、附魔 / 升级预览、对局历史与回放、阵容推荐，以及后台上传。

## 功能

下列功能和快捷键说明适用于桌面版；Android 使用触控入口，支持范围见[仓库首页的功能列表](../README.md#功能)，交互细节见 [Android Host](docs/architecture/android-host.md)。

**对局界面**

| 功能 | 说明 | 操作 |
|---|---|---|
| 战斗状态条 | 局内底部显示黄铜铭牌，复用游戏原生贴图与字体，提供逻辑战斗时间、0.5× / 0.67× / 1× 速度和暂停 / 继续 | 设置中的「战斗状态」开关控制显示；点击倍速数字循环，点击右侧按钮暂停 / 继续 |
| 附魔 / 升级预览 | 预览物品升级 / 附魔后的效果，三档可视性（Off / 智能 / 常显，默认常显） | 按住 Ctrl / Shift 手动覆盖 |
| 卡牌图鉴 | 全屏 Item / Skill 图鉴，支持英雄、品质、体型、来源、天数筛选 | Tab 键或大厅 dock 按钮 |
| 十胜阵容 | 选择商店、当前阵容和箱子里的物品，查询匹配的十胜阵容 | 局内按 CapsLock 开关。在野怪详情中右键点击物品，可将它临时加入「商店物品」并选中，关闭面板后移除 |

**记录与回放**

- 活跃 run 自动写入本地 SQLite；游戏内历史面板可浏览 runs、PVP battles、ghost battles，并预览保存的战斗快照。
- PVP 战斗回放数据本地保存，条件满足时可在历史面板中回放。
- 终局总结页动画稳定后自动截图并保存元数据，之后才放行 `Continue` 按钮。

**云同步（可选，默认按项说明）**

- run / replay 后台上传到 V6 后端，仅在不处于 live run 时执行。
- BazaarDB 截图上传默认关闭；启用后终局截图快照推到 V6 后端，由 BazaarDB 队列拉取。
- Anonymous Mode 可将本地玩家名替换为 `Anonymous`。

## 安装（玩家）

桌面版用[安装器](https://bazaarplusplus.com/download)安装：mod 的 DLL、依赖和原生组件由仓库根目录的 Payload Inventory 定义，手动复制容易漏。首次运行后，配置文件生成于 `BepInEx/config/BazaarPlusPlus.cfg`。

Android 从同一下载页获取独立的 BazaarPlusPlus Android App APK（`com.bazaarplusplus.android`，不修改官方游戏，在其进程内加载已安装的官方版 The Bazaar 与模组），安装步骤见[仓库首页](../README.md#下载与安装)。设置位于游戏自带的设置界面，配置保存在 `MelonLoader/UserData/BazaarPlusPlus.cfg`。

## 从源码构建（开发者）

在仓库根目录用 `just mod::<命令>` 构建和测试，`just --list mod` 列出全部命令；环境要求见[开发命令](../docs/development.md)。`just mod::build` 只编译，部署进游戏用 `just mod::build --deploy`（它会在游戏更新后修复 macOS trampoline，`dotnet build` 不做这一步）。游戏程序集通过 `ManagedPath` 从快照锁 `build/game-libs.lock.json` 解析（词条见根 `GLOSSARY.md` 的 Snapshot Lock）：先执行 `just mod::fetch macos online`（Windows 用 `windows`），它先用 `game-libs/` 里已核对的快照，再接受 `globalgamemanagers` 版本串与 Managed 目录 sha256 都与锁条目一致的本机 Steam 安装（版本一致而 sha256 不同直接报错），否则从私有存储取包到 `game-libs/`；取不到时报错并列出两个版本串，切换 Steam 分支或等锁更新。显式 `-p:ManagedPath=/path/to/Managed` 覆盖解析；`mod::check` 只核对 `BPP_MANAGED_PATH`（未设时为 `ManagedPath.props` 解析出的目录），`release::prepare` 拒绝不对应任何锁条目的目录。

Android Host 单独构建：先执行 `just mod::fetch android publisher` 获取 Interop Snapshot 和 Loader Release，再执行 `just mod::android-build`；连接设备后用 `just mod::android-deploy` 部署。设备验证见[Android 冒烟](../docs/development.md#android-冒烟)。

## 数据与网络行为

- 对局记录与战斗回放保存在本地；桌面版默认保存终局截图，Android 仅在开启 BazaarDB 上传时采集并随 Bundle 上传终局截图。
- 对局与回放上传不携带鉴权凭证，且只在非 live run 状态下执行上传扫描；Ghost 对战发现与 BPP 账号绑定使用游戏的 session token。
- 十胜阵容种子由构建管线嵌入，运行时在本地缓存过期后后台刷新；桌面与 Android 共用的语音字幕目录也沿用这一加载流程。
- 云端后端（上传、ghost battles、BazaarDB 快照投递）在 monorepo 的 `bazaarplusplus-server/`；mod 侧 HTTP 客户端在 `src/BazaarPlusPlus.ModApi/`。

## 文档

文档与代码冲突时，以实际实现为准。从 [docs/README.md](docs/README.md) 的文档索引开始；后续工作、需求与 bug 在 [GitHub Issues](https://github.com/BazaarPlusPlus/BazaarPlusPlus/issues)。

## License

MIT License，见 [LICENSE](LICENSE)。
