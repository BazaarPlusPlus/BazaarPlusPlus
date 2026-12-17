# 三个平台用同一条规则判断游戏兼容

三个平台曾用不同的方法判断"已装的游戏"与"BPP 适配的游戏"是否一致。Android App 比较游戏代码哈希。Android 的 mod 却比较 `versionName` 里的 build 号：只改内容的游戏更新后，App 正常放行，mod 却提示"去更新游戏"。桌面不记录适配的游戏，游戏更新后，用户看不到 BPP 是否已经适配。下载页的桌面卡片和 Android 卡片字样相近，事实不同，都没有兼容结论。

## 决定

### 一个概念：游戏代码身份

Game Code Hash 推广为**游戏代码身份**（Game Code Identity）：

| 平台 | 游戏代码身份 | 已有的使用者 |
|---|---|---|
| Windows、macOS | `Managed/` 目录摘要（`managedDirectoryDigest`，锁条目的 `sha256`） | `steamChangeKind` 的 `code`/`content` 分类 |
| Android | `libil2cpp.so` 与 `global-metadata.dat` 的 sha256 | `captureKind`、Android App 的 `LaunchGate` |

只改内容的游戏更新不改变它。所以三个平台都按它判断，不按 `versionName` 或 build 号判断。

### 一条规则：结果

| 结果 | 条件 | Android App | Android mod 主菜单 | 下载页卡片 |
|---|---|---|---|---|
| 已适配 | 已装游戏的代码身份等于一个适配的游戏 | 可以用 BPP 启动 | 不加后缀 | 适配游戏、在线游戏、"已适配" |
| 未适配 | 不同，且已装游戏不比适配的旧 | 不能用 BPP 启动，提示等待适配 | "未适配" | 适配游戏、在线游戏、"等待适配" |
| 游戏较旧 | 仅 Android：不同，且已装游戏的 `versionCode` 小于适配的 | 不能用 BPP 启动，提示先更新游戏 | "请更新游戏" | 不出现 |
| 未知 | 读不到任一方 | 按 App 的门禁 | 不加后缀 | 只显示适配游戏 |

- 桌面没有"游戏较旧"。Steam 会自动更新游戏，而且桌面的 build 号在渠道之间不能比较。
- Android 每个来源各有一个适配（[ADR 0012](0012-android-app.md)）。"已适配"是等于任一适配的游戏。

### 每个平台在哪里比较

- **桌面**：只有下载页比较。它用平台清单的 `game`（`{ gameVersion, managedSha256 }`，取自构建记录的锁条目）与 Game Status 的 `managedSha256`。桌面 mod 不比较，主菜单也不显示适配状态。
- **Android App**：`LaunchGate` 在启动前比较，"游戏较旧"按同一来源的适配判断（ADR 0012）。只有"已适配"能用 BPP 启动。
- **Android mod**：读启动记录里 App 算好的游戏哈希与 `versionCode`，与平台清单的 `adaptations` 比较（`AndroidGameUpdate`）。等于任一适配的游戏就是已适配；否则任一适配的 `versionCode` 更高就是"游戏较旧"。启动记录缺失或不可信时是"未知"。运行中的游戏已经匹配过一个适配，每个来源的适配只会向前走，所以 mod 不需要知道来源。
- **下载页的 Android 卡片**：每个来源一行。发行商一行用 `game-status/android.json` 与发行商适配的游戏比较。Play 没有在线游戏的数据，这一行显示适配的游戏，并标为已适配。
- **上传**：不按适配结果改变。桌面照常上传；Android 只有已适配时才运行 mod。

### Android 保留启动门禁

- 未适配时，Android 不用最新发布的 interop 启动。interop 按元数据 token 绑定方法，游戏代码一变就会绑错。模拟器实测：游戏代码不同时，每次启动都 `SIGSEGV`。

### Game Status 的 Android 对象

- Android 的在线游戏写进单独的公开对象 `game-status/android.json`，由 `android-apk-watch.yml` 写入，只覆盖发行商来源。
- 它不并入桌面的 `game-status/latest.json`。那份文档按 Steam buildid 整体替换，两个工作流写同一个对象会互相覆盖。

### `VERSION` 只在发版时升

- `steam-snapshot-channel.yml` 与 `android-apk-watch.yml` 都只开改锁的 PR，不升 `VERSION`。发版时由人另开一个升 `VERSION` 的 PR，再运行 `release.yml`。
- 发版本来就要人来做：合并改锁的 PR、运行 `release.yml`、提升。机器人升版只省下一个很小的 PR。两个 watch 用同一条规则更简单。

## 否决的方案

- **Android 未适配时也用最新发布的 interop 启动。** 本记录起初这样决定，接受闪退或读错数据的风险。实测是每次启动都闪退，见"Android 保留启动门禁"。
- **按 `gameVersion` 或 build 号比较。** 只改内容的更新会被判为"未适配"。桌面的 build 号在渠道之间也不能比较。
- **未适配时关闭上传。** 用户决定照常上传，与桌面相同。
- **桌面也在未适配时阻止加载。** 它推翻 [ADR 0004](0004-snapshot-lock.md) 的 Harmony 降级。
- **桌面 mod 在主菜单显示"未适配此游戏版本"。** 曾实现过：构建时把锁条目嵌入程序集，启动后在后台线程算已装游戏的 `Managed/` 摘要。实测后放弃。桌面 mod 未适配时照常运行，靠 Harmony 降级。这个后缀只会让人担心，换更短的说法也一样。用户想知道时看下载页。
- **桌面 mod 读平台清单的 `game`。** mod 只关心自己编译时用的游戏。"新版本适配了新游戏"已经由自更新提示。
- **只有 Android 的 watch 升 `VERSION`，或两个 watch 都升。** 前者两条规则不一致。后者让桌面每次游戏代码更新都多一个不一定发布的版本号。
- **Android 并入 `game-status/latest.json`。** 两个写入方会互相覆盖。

## 代价

- 桌面用户在游戏里看不到 BPP 是否已适配当前游戏，要看下载页。
- 游戏更新后、采集完成前，Game Status 仍是旧值，下载页这段时间仍显示"已适配"。
- Android 的游戏代码变了以后，发 Android 版要多开一个升 `VERSION` 的 PR。这个版本发布之前，Android 用户只能原版启动。
- Play 来源没有 Game Status。Play 出了新版本，下载页的 Play 一行仍显示"已适配"。
