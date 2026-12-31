# 快照锁钉住游戏派生的构建输入

## 背景

mod 编译依赖游戏本身：

- 桌面对着游戏 `Managed/` 目录里的程序集编译。
- Android 客户端是 IL2CPP 构建，没有 `Managed/`。Android 宿主对着 Il2CppInterop 生成的代理程序集编译，它们由 `libil2cpp.so` 与 `global-metadata.dat` 生成。运行时还要 LemonLoader 的 Loader Release。

以前 `ManagedPath.props` 从本机 Steam 安装目录找程序集，所以构建只能在装了游戏的专用机器上运行。同一个安装目录轮流挂 `public`、`staging`、`public_test_realm` 三个分支。哪一套程序集参与编译，取决于机器当时挂的分支。构建记录只有 DLL 哈希，查不到游戏版本。[mod ADR 0010](../../bazaarplusplus-mod/docs/adr/0010-compile-against-game-supplied-libraries.md) 把编译器当作兼容性检查，但云端没有一个 job 对着游戏程序集编译。

## 决定

### 一份锁，一个私有桶

游戏派生的构建输入都钉在一份提交的快照锁里：`bazaarplusplus-mod/build/game-libs.lock.json`，格式由 `release/snapshots/snapshot-lock.ts` 校验。

| 键 | 钉住什么 |
|---|---|
| `{macos,windows}-{online,staging,ptr}` | 这个平台与渠道的 `Managed/` 目录 |
| `android-publisher`、`android-play` | 这个 Android 来源的 Interop Snapshot、Loader Release、官方 APK（Play 还有 split APK），以及生成 interop 的工具链 |

- 条目的身份是游戏版本串，sha256 只用来核对。
  - 桌面的版本串是 Unity 的 `Application.version`，例如 `1.0.12575-staging-macos-arm64-fecb8f8e`。它带构建号、渠道、平台和游戏提交。它在 `globalgamemanagers` 里，不在任何 DLL 里。mod 日志和用户报告里也是这个串。
  - Steam buildid 只记录来源。同一个游戏提交可以对应多个 buildid。
  - Play 的版本串只有 `x.y.z`（如 `1.0.10`），一个版本串可以对应多个 build。所以 Android 的本地快照目录和私有桶里的快照清单都用锁键加 `versionCode` 命名（如 `android-play-13333`）。
- 快照按内容 sha256 存在私有 bucket `bazaarplusplus-game-libs`，构建前取到 git 忽略的 `bazaarplusplus-mod/game-libs/`。
- 快照不进公开仓库、Actions cache 或 Payload Inventory，与 mod ADR 0010 不分发游戏自带库的规则一致。唯一的例外在发布时：Interop Snapshot 打成签了名的 Interop Package，放进公开桶给 App 下载（[ADR 0012](0012-android-app.md)）。
- 官方 APK 也进私有桶。发行商在同一个 URL 原地覆盖文件，CI 又拿不到 Play 的 APK，所以锁里的 APK 过后就下载不到了。重新生成 interop、在模拟器上装锁定的游戏，都要用它。
- Loader Release、Patcher、UnityDependencies 和 Cpp2IL 也进私有桶，上游删了 tag 也能复现。UnityDependencies 按 Unity 版本去掉构建后缀取包（如 `6000.3.27f2` 对应 `6000.3.27`），换版本时用 `--unity-deps <Managed.zip>` 指定新包。生成时将解压目录传给 Patcher 的 `--unity-libraries`。用 `--interop` 采用现成的 interop 时，这些工具链字段记录的是重新生成要用的输入。
- interop 摘要覆盖目录里的每个顶层文件，不只 DLL，因为 Interop Package 打包的是每个文件。
- interop 的生成结果不逐字节确定：`interop-manifest.json` 带生成时间。所以锁钉的是存下来的那份字节，只在推进锁时重新生成。
- 两个 Android 条目钉同一个 Loader Release 和同一组 `nativeLibs`，因为 App 只带一份运行时。为空的条目采集时沿用另一个条目的工具链。

### 只从锁解析

- `ManagedPath`、`InteropPath` 与 `LemonLoaderPath` 只按这个顺序解析：显式的 `-p:` 覆盖、锁条目指向的快照、报错。见 `bazaarplusplus-mod/build/ManagedPath.props` 与 `bazaarplusplus-mod/build/InteropPath.props`。
- 桌面还接受本机 Steam 安装，但只在它的版本串与 `Managed/` 摘要都和锁条目一致时。不一致就报错，并列出两个版本串。这样没有存储凭据的贡献者仍能对着 `online` 构建，而输入仍由锁决定。
- Steam 路径探测此外只给 `--deploy` 的 `GamePath` 和 `just mod::snapshot` 用。
- 构建记录写入所用的锁条目（`lockEntry`）。每个产物都能说明它对着哪个平台、渠道和游戏编译。
- 发布与 Mod 检查因此能在 GitHub 托管的 runner 上运行，不再需要装了游戏的专用机器。

### 每个平台一个 mod

- 每个桌面平台只出一个 mod 二进制，对着本平台的 `online` 条目编译。它靠运行时的 Game Build Channel 检测和逐类 Harmony 补丁降级，在三个渠道上运行。
- Android 为每个来源各编译一份，对着这个来源的 interop。
- `staging` 与 `ptr` 只用于兼容性编译（`just mod::matrix`）。改锁的 PR、手动检查和发布前都跑它；发布前失败会阻止签名与上传。普通源码 PR 只验证 `online`，预览渠道的问题可能到发布前才发现。哪些改动触发哪些检查，由 `.github/scripts/checks-scope.ts` 判定。
- 这个门禁有两个出口。预览渠道的 buildid 低于同平台 `online` 时，矩阵自动跳过它，因为它没有 `online` 以外的游戏改动。预览渠道编译失败、又不应挡住 `online` 发布时，这次发布可以设 `skip_preview_channels`。
- fork PR 拿不到私有桶的凭据，依赖游戏的 job 在 fork 上跳过。

### 采集自动，改锁要人合并

- **桌面。** `.github/workflows/steam-snapshot-watch.yml` 定时为每个渠道运行 `steam-snapshot-channel.yml`。每个渠道各自失败，各自开 PR。
  - `bazaarplusplus-mod/tools/SteamSnapshot` 用操作员保存的 refresh token 登录，不经 Steam Guard。它从 depot 只下载 `globalgamemanagers` 和旁边的 `Managed/`。它不依赖安装目录结构，所以 Linux runner 能采集两个平台。
  - `staging` 与 `ptr` 是要访问代码的私有分支。工具用访问代码换取分支的 key，再读这个分支。
  - buildid 是应用级的，任何 depot 变化都会移动它，所以它只决定何时采集。采集后，`Managed/` 摘要变了是 `code`，只有版本串变了是 `content`，都没变是 `none`。`none` 不改锁，也不开 PR。
- **Android 发行商。** `android-apk-watch.yml` 定时比较官方 APK 与锁。变了就下载 APK，生成 interop，采集 `android-publisher`。interop 只能在 Linux x64 上生成。
- **Google Play。** CI 拿不到 Play 的 APK。同一个工作流只比较商店页的版本，较新时开 issue。由人从设备取 base 与 split APK，上传私有桶，再手动运行 `android-apk-watch.yml` 并传入 `play_apks`。
- 每次采集只开一个只改锁的 PR，由人合并，不升 `VERSION`（[ADR 0016](0016-one-game-compatibility-rule.md)）。
- 这些 PR 由 `GITHUB_TOKEN` 开，不触发检查。所以 `code` 采集由 watch 自己跑 Mod 检查，结果写进 PR 正文。检查失败也开 PR：这正是游戏改动的提前信号，适配提交加在这个分支上。更新的 build 会关闭旧的机器人 PR，但不关闭带人工提交的 PR。
- Steam 登录与访问代码只放在 `steam` GitHub Environment 的 `STEAM_SNAPSHOT_LOGIN` 与 `STEAM_BETA_PASSWORDS` 里，只有 `steam-snapshot-channel.yml` 与 `card-art.yml` 中读 Steam 的步骤能拿到（`card-art.yml` 只用登录）。工具运行时带着登录，所以它的 NuGet 依赖由提交的 `packages.lock.json` 锁定。
- `android-apk-watch.yml` 对第三方 APK 运行 Patcher 与 Cpp2IL，所以它只用仓库级的 R2 token，不进持有 Android 发布密钥的 `release` 环境。
- 手动采集仍然可用：`just mod::steam-capture`、`just mod::snapshot-android`。没有 Steam 登录的机器用 `just mod::snapshot` 采集本机挂着的分支。

### Game Status

watch 顺带写公开的 Game Status，下载页不必等发布就能显示在线游戏。

- 桌面只写 `online`，而且只在锁或打开的锁 PR 记录了这个 build 时写，因为版本串来自采集。`staging` 与 `ptr` 是私有分支，只写进运行摘要。
- Android 只写发行商来源。
- 下载页怎样比较，见 [ADR 0016](0016-one-game-compatibility-rule.md)。

## 否决的方案

- **按渠道各出一个 mod 二进制。** 三个分支共用一个安装目录，installer 不区分渠道，多出的产物只会装错。
- **只存编译用到的约二十个 DLL。** Assembly-CSharp 的类型解析会牵连其他 Unity 模块，`Managed/` 摘要也覆盖整个目录。省下的体积不值这份不确定。
- **把快照放进私有 git 仓库或 GitHub Packages。** 每份约 46 MB，每次更新都让历史膨胀。R2 已有凭据和条件写入脚本。
- **手工采集。** 曾经因为 Steam Guard 在无人值守环境下不可靠，把采集留在挂了对应分支的机器上手工做。结果同一渠道的两个平台相差很多版本，发布也要跳过过期的预览渠道。保存的 refresh token 不经 Steam Guard，所以改为自动采集。
- **DepotDownloader。** 它把登录存在自己的本地存储里，不能从环境变量读，也不能只读分支状态而不下载。
- **用 `api.steamcmd.net` 判断版本变化。** 它是第三方服务，也看不到私有分支。
- **只存 interop，需要 APK 时从发行商 CDN 下载。** 发行商在同一个 URL 原地覆盖文件，锁里的 APK 过后就下载不到了。
- **interop 摘要只算 DLL。** Interop Package 打包每个文件，DLL 以外的文件就不受锁约束。
- **为 Android 预留 `staging`、`ptr` 空键。** Android 没有这两个渠道的采集来源，空键只会一直告警。
- **为 watch 的 PR 派发 `checks.yml`。** 手动运行的汇总叫 `Manual checks (…)`，满足不了必需的 `Checks summary`。它还总会加上 `staging`、`ptr` 矩阵和性能测试：预览渠道的问题会让 `online` 的 PR 失败，而这不是这个 PR 要回答的问题。

## 代价

- 游戏一更新，本机 Steam 就和锁不一致。锁推进前，没有存储凭据的贡献者无法构建。
- 凭据会失效。refresh token 或访问代码失效后任务会失败，只有操作员能更新。账号必须拥有游戏，所以建议用专用账号。
- `none` 不改锁，所以直到下一次游戏更新，每次运行都重新下载这些文件。
- watch 的 PR 没有 `Checks summary`，合并要管理员权限。
- Play 每次更新，都要有人从设备取 APK。
- 私有桶每个 Android 游戏版本多约 2.8 GB。
