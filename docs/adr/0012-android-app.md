# Android 由 BPP 的 Android App 在本进程里加载已装的官方游戏

Android 版游戏是 IL2CPP 构建。mod 要靠 LemonLoader 和由游戏代码生成的 interop 才能运行。目标用户没有开发背景，安装只能是"装一个 App"。

BPP 是官方合作的 mod 开发商。合作方授权两件事：在 BPP 的 App 里运行官方游戏；在公开桶里分发由游戏生成的 interop。授权不包括分发游戏本体：官方 APK、`libil2cpp.so` 与 `global-metadata.dat` 不进公开桶，也不进 BPP 的 App。

下文的 **Android App** 指包名为 `com.bazaarplusplus.android` 的 BPP 启动器。它不是 mod 的 Android Host（`BazaarPlusPlus.Android`），也不是官方游戏。

## 决定

### 加载方式

- Android App 在自己的进程里加载用户已装、未修改的官方游戏（`com.tempogames.thebazaar`）。它只用公开 API：`AppComponentFactory`、`PathClassLoader`、`ContextWrapper`。
- 游戏的 Activity 由游戏全部 APK（base 与 split）建成的类加载器创建。游戏看到的 Context 报告游戏的包名与资源。所有可写目录都在 Android App 的沙盒里。
- 所有支持的系统都用 Route B。App 将运行时和 interop 包分别解压到 `no_backup/loader/<runtimeZipSha256>/` 和 `no_backup/interop-trees/<interopSha256>/`，解压完成后原子改名。相同摘要直接复用。启动前检查 `payload.json`，再用 `LEMONLOADER_RUNTIME_DIR` 和 `LEMONLOADER_INTEROP_DIR` 把目录交给 LemonLoader。游戏资源保持原样。
- Unity 按绝对路径从 `nativeLibraryDir` 加载 `libmain.so`。所以 Android App 解压自己的原生库，并建一个链接目录（`LibraryLinks`）。游戏没有解压的库从游戏 APK 内部加载。
- 系统杀进程后，可能直接恢复游戏的 Activity。这时游戏还没有准备好。Android App 改为打开启动器，重新走一遍门禁（`RestoreActivity`）。
- 包名一经发布永不更改。Android 只允许同包名、同签名证书的 APK 覆盖安装（[ADR 0009](0009-android-release-key.md)）。
- Android App 最低 API 29（Android 10）。发行商 APK 最低 API 25，可用于 Android 10 和支持该 API 级别的 HarmonyOS 2–4 设备。Google Play 版游戏仍要求 API 32。

### 每个 Android 来源一个 Game Adaptation

- 官方游戏有两个 Android 来源：`publisher`（发行商 APK）与 `play`（Google Play）。两者包名相同，但游戏代码不同，签名证书不同，build 也不同步。用户换来源前必须先卸载游戏。
- 客户端没有强制更新，所以玩家的游戏版本是分散的。每个产品版本为每个来源各发布一个 Game Adaptation：这个来源最新游戏的 interop 包，加上对这个 interop 编译的 Managed Payload。
- 每个适配都要单独编译。同一份 mod 源码不一定能对每个 interop 编译。能编译时，签名、重载或 enum 值的变化也会让 DLL 在别的 interop 上运行出错。
- 快照锁每个来源一个固定键：`android-publisher` 与 `android-play`（快照锁见 [ADR 0004](0004-snapshot-lock.md)）。这两个键就是维护列表。来源出了新版本，就替换这个键。这个来源的旧版本进"请先更新游戏"档，用户可以从同一来源更新。
- 两个键钉同一个 Loader Release 和同一组 `nativeLibs`，因为 Android App 只带一份运行时。发布时核对所有适配的运行时摘要相同。
- 每个来源的游戏签名证书钉在 `release/android/android-manifest.ts` 的 `ANDROID_GAME_SIGNERS`，由平台清单发给 Android App。Android App 按已装游戏的签名证书判断来源，不按安装器包名判断：用 adb 装的 Play split，安装器不是 Play。
- master 对某个来源编译失败时，发布停止，先修 mod。Android App 只接受 `adaptations` 恰好有 `publisher` 与 `play` 两项的清单。所以删除一个来源，要先发布一个改了这条规则的 Android App。
- 发行商来源由 `android-apk-watch.yml` 自动采集。CI 拿不到 Play 的 APK，Play 来源由人从设备上取 APK 再采集（见 ADR 0004）。

### 启动门禁

Android App 在已装游戏的全部 APK 里计算 `libil2cpp.so` 与 `global-metadata.dat` 的 sha256，合称**游戏代码哈希**。然后和平台清单的 `adaptations` 比较（`LaunchGate`）：

| 档位 | 条件 | BPP 启动 | 原版启动 |
|---|---|---|---|
| 已适配 | 哈希等于任一适配的游戏 | 可用，用这个适配 | 可用 |
| 等待适配 | 哈希不同，`versionCode` 不小于同一来源适配的；或签名证书不属于任何来源 | 不可用 | 可用 |
| 请先更新游戏 | 哈希不同，`versionCode` 小于同一来源适配的 | 不可用，链接指向这个来源 | 可用 |
| 离线且无缓存 | 读不到平台清单，也没有可用的携带版本 | 不可用 | 可用 |
| 注入版副本 | 任一游戏 APK 含 `assets/LemonLoader/` | 不可用，提示先卸载 | 不可用 |
| 未安装 | 找不到官方游戏 | 不可用，引导安装 | 不可用 |

- 只比游戏代码，不比 `versionName`。只改内容的游戏更新不需要新的适配（[ADR 0016](0016-one-game-compatibility-rule.md)）。
- 先比哈希，再看签名证书。所以读不到签名证书时，已适配的游戏仍然可用。
- `versionCode` 只在同一来源里比较。两个来源的 build 不同步。跨来源比较会让用户卡在"请先更新游戏"，而更新链接给不出更新的版本。
- 哈希不同时绝不用 BPP 启动。interop 用 `GetIl2CppMethodByToken` 按元数据 token 绑定方法。游戏代码一变，token 就会移位，方法会被悄悄绑错。
- 注入版副本（否决的 A 方案）的代码哈希可以与官方游戏相同。但 LemonLoader 会把它自带的旧 Mods 部署进游戏存储，所以先判断这一档。
- 读不到平台清单时，用上一次校验过的清单和 APK 携带的版本中较新的一个。
- 调试构建的 Development interop 是门禁的一个输入。有它时，等待适配、请先更新游戏、离线且无缓存三档也允许 BPP 启动，因为开发者的 interop 与自己的快照锁一致。发布构建没有 Development interop。
- 原版启动直接打开官方游戏，不经过 Android App 的任何代码。

### 发布产物

- Android 每次发布有三类产物，都在公开桶里：Android App APK；每个来源一个 interop 包；每个来源一个 Managed Payload。
- Android App APK 放在版本目录下，由 BPP Android 发布密钥签名（[ADR 0009](0009-android-release-key.md)）。它的 `versionCode` 由产品版本算出。
- interop 包是一个确定性 zip，只含 `assets/LemonLoader/runtime/interop/` 下的文件。它按 zip 的 sha256 内容寻址（`android/interop/<sha256>.zip`），相同的包只上传一次。打包时排除 Android 不读取的 `*.db`，只保留生成清单和从预备好的 Mod、UserLibs、Loader 及其固定依赖沿 `AssemblyRef` 递归可达的 interop DLL。私有快照仍按完整目录校验。
- Managed Payload 由 minisign 签名，由 Updater 验证（mod [ADR-0014](../../bazaarplusplus-mod/docs/adr/0014-managed-payload-self-update.md)）。
- 平台键 `android-aarch64` 是永久线上契约。平台表（`release/release-platforms.ts`）里 Android 是 `kind: 'android'`，没有任何 Tauri 字段。
- Android 不在 `latest.json` 的 lockstep 集合（`LOCKSTEP_PLATFORM_KEYS`）里，可以跳过版本，只写自己的 Platform Release Manifest。候选构建与按平台提升见 [ADR 0001](0001-product-release-promotion.md)。大陆镜像的规则与桌面相同（[ADR 0002](0002-mainland-mirror-check.md)）。
- 平台清单的格式由 `release/android/android-manifest.ts` 拥有。每个来源在 `adaptations` 里有一项：签名证书、游戏、interop、Managed Payload。顶层的 `game`、`interop`、`managedPayload` 等于 `adaptations.publisher` 的，因为已安装的旧 Android App 与旧 mod 只读顶层字段。
- Payload Inventory 用 `melonloader` 宿主列出游戏存储里的 Mods，用生产者 `android-app` 列出 Android App APK 里的运行时文件。Android 不另写一份清单。

### interop 声明

- interop 是 LemonLoader 在 mod 与 Updater 之前加载的托管代码。平台清单没有签名，所以 interop 不能只靠清单里的 sha256。
- 每个 interop 包有一份签名的 interop 声明。声明的内容是格式标记 `bpp-interop-v1`、zip 的 sha256、`il2cppSha256`、`metadataSha256` 和用途 `release <产品版本>`。算法是 SHA256withRSA，密钥是 Android 发布密钥。样例在 `release/fixtures/android-interop/`。
- 声明把 interop 绑到它适配的游戏代码。被篡改的清单不能把一份真的 interop 配给另一个游戏。
- 用途把 interop 绑到产品版本。Android App 只接受用途等于平台清单版本的声明，而 Updater 验证同一版本的 Managed Payload。所以改清单的人不能把一个版本的 interop 配给另一个版本的 Mods。
- Android App 内置发布证书（`res/raw/bpp_release_cert.der`），测试把它钉到 `ANDROID_RELEASE_SIGNER_SHA256`。Android 10 原生支持 SHA256withRSA。调试构建内置同一份证书，所以也能用正式发布的 interop。
- 解压时只接受 `assets/LemonLoader/runtime/interop/` 下的直接子文件，拒绝嵌套路径和越界条目。

### Android App 携带的内容

- 运行时：Loader Release、`libe_sqlite3.so`（锁条目的 `nativeLibs`）与 Updater（`BazaarPlusPlus.Updater.dll`，在 LemonLoader 的 `deployment/Plugins/` 下）。它们的摘要是 `nonManagedPayloadDigest`，只由 `androidNonManagedPayloadDigest` 一处算出。
- Loader Release 与 Updater 先打成不压缩的 zip，再整体用 xz 压缩（`assets/lemon-runtime.zip.xz`）。这样 APK 比逐文件 deflate 小约 3 MB。`runtimeZipSha256` 是里面那个 zip 的摘要，不随 xz 版本变。Android 没有公开的 xz API，所以 Android App 带 `org.tukaani:xz` 解压。
- 携带版本：构建时所有适配的 interop 包与 Managed Payload 的文件，以及描述它们的 `release.json`，都在 `assets/bpp-release/` 下（`CarriedRelease`）。没有它时，网络差的新用户装好 APK 后仍然进不了游戏。
- 所有适配的 interop 文件合成一个 xz 归档，Managed Payload 的文件合成另一个。两个来源的同名文件相邻，内容相同的只存一份，所以两套 interop 从约 30 MB 降到约 11 MB。代价是解一个来源也要读完整个归档，首次启动更慢，启动器为此显示解压进度。
- `packages.json` 按 zip 的 sha256 列出每个包的文件和每个文件的 sha256。APK 里没有原来的 zip，所以 Android App 不能再核对 zip 的 sha256：它照常验证 interop 声明对 zip sha256 的签名，再从索引取这个 sha256 的文件，逐个核对。从 zip sha256 到文件的对应关系由 APK 签名保证，与内置的发布证书相同。
- 公开桶里的 interop 包与 Managed Payload 仍是普通 zip，签名和内容寻址都针对 zip 的字节。
- interop 包与 Managed Payload 也可以单独下载。所以新版本发布后，已装的 Android App 不用重装，就能用新的适配。

### 下载与暂存

- 需要 interop 包或 Managed Payload zip 时，Android App 先找携带版本里同一 zip sha256 的包，没有才下载。下载先写临时文件，校验大小与 sha256 后再改名。interop 包还要验证声明。
- Managed Payload 暂存到 Data Root 的 `Updates/<版本>/`，布局与 Core 的 `ManagedPayloadStager` 相同（`ManagedPayloadStaging`）。zip 里只能有签名的清单和 `MelonLoader/Mods/`、`MelonLoader/UserLibs/` 下的文件。有任何别的条目，就拒绝整个 zip。
- minisign 签名只由 Updater 验证。API 29 没有 Ed25519，而 Updater 已经带着验证实现和钉住的公钥。
- 启动前，Android App 删除 `Updates/` 下这次没有暂存的版本。这样 Updater 只会换入与这次 interop 对应的 Mods。
- 在 Android App 里运行时，mod 不自己下载和暂存 Managed Payload，只提示用户从 BPP App 重新启动。这样换入的 Mods 总是对应 Android App 这次选定的 interop。
- Updater 拒绝一份暂存时会删除它，游戏照常启动，但没有新的 Mods。Android App 记住自己暂存的版本。下次启动发现没有装上，就提示"上次安装 Mods 失败"，提供诊断导出，再暂存一次。

### 换游戏时重新暂存

- Updater 只在暂存版本高于已装版本时换入（`ManagedPayloadSwap`）。它不知道已装的 Mods 是为哪个游戏编译的。
- Android App 记录已暂存的 Mods 对应的游戏代码哈希。游戏切换、没有游戏记录，或已装清单的 `history-database-user-version` 与发布的 `historyDatabaseUserVersion` 不同时，跳过版本比较。完整 zip 或增量分块校验成功后才删除已装清单列出的 Mods、UserLibs 文件和清单，保留 `MelonLoader/UserData/` 与 `BazaarPlusPlusV6/` 下的用户数据。这样覆盖安装后旧 Updater 也能换入跨库版本的 Mods。
- Android 只有 mod 打开并迁移历史库。发布时的 `selfUpdatable`、游戏内检查和 Android Updater 都允许跨库版本更新，仍要求运行时摘要一致。桌面安装器也读取历史库，因此桌面仍要求库版本一致。
- 只删清单不够。清单不在时，Updater 改读 `BazaarPlusPlus.version`，把同版本的暂存当作过期删除，Play 用户就会加载发行商的 Mods。文件都删掉后，Updater 把已装版本看作 0.0.0，就会换入。
- Updater 仍然拒绝换入时（例如运行时摘要不同），游戏不带 Mods 运行，不会因为别的游戏的 Mods 崩溃。

### 启动记录

- 每次 BPP 启动之前，Android App 在游戏存储写 `MelonLoader/UserData/BazaarPlusPlus.launch.json`，先写临时文件再改名。写不成功就不启动。
- 它记录写它的进程号、Android App 与它的运行时摘要、这次的产品版本、游戏和 interop。游戏就在这个进程里运行，所以 mod 用自己的进程号判断记录是不是这次启动写的。
- 格式的 owner 是 `LaunchRecord` 和共享 golden `bazaarplusplus-android/contracts/launch-record.v1.json`。mod 与 Updater 的读取用同一份 golden 测试。加字段要升 `schemaVersion`，并在同一个 PR 里改 mod 的读取。
- 记录不存在：这次不是 Android App 按平台清单启动的（例如 Development interop 的开发部署）。mod 记日志，正常运行。
- 记录读不了、`schemaVersion` 不认识、进程号不对，或产品版本与正在运行的 Mods 不同：mod 记日志，正常运行，上传照常。
- Updater 用暂存清单的 `nonManagedPayloadDigest` 与启动记录里 Android App 的摘要比较，不与已安装清单比较。已安装的 Mods 是旧 Android App 暂存的，记的是旧运行时的摘要。

### 游戏存储

- 游戏与 LemonLoader 看到的外部文件目录是 Android App 内部存储里的 `no_backup/game-external/`（`GameStorage`），不是 `Android/data/`。
- 在 16 KB 页面的设备上，fuse-bpf 会截断 `Android/data/` 下的目录列举。LemonLoader 因此找不到 interop 程序集。

### Android App 管理 LemonLoader 的部署状态

- LemonLoader 按**游戏**的 `lastUpdateTime` 判断要不要重新部署。在 Android App 里，Android App 更新或只换 interop 时，这个值都不变，LemonLoader 就不会重新部署。
- Android App 记录上次启动的 App `versionCode` 与 interop 包的 sha256（`LoaderDeployment`）。App 更新时删除部署标记、程序集链接和已部署的 Updater，让 LemonLoader 重新放入新版 Updater。只换 interop 时，仅删除 interop 标记与程序集链接，保留 Updater。
- 仅运行时变化时，已装的 Mods 与 Data Root 不动。新运行时与已装 Mods 的摘要不同，由 Updater 按启动记录比较解决。

### Android App 的版本与更新提醒

- Android App 每个产品版本照常构建和发布，版本号就是产品版本。
- 有新版 Android App 时，启动器只提醒，不拦任何启动。
- 只在新版的 `nonManagedPayloadDigest` 与 Android App 自己的不同时才提醒。运行时不同，Updater 会拒绝新版 Mods。运行时相同，已装的 Android App 照样能用新的适配。
- 运行时不同而用户没有更新时，Android App 照常暂存，Updater 拒绝换入，这次启动继续用已装的 Mods。Android App 不保留上一版做回退。

## 否决的方案

- **A：注入官方 APK，由 BPP 签名分发。** 6.2.5 之前曾这样做：把 LemonLoader、interop 与 Mods 注入官方 APK，由 BPP 签名后整包分发。因为代价太高而放弃：用户要先卸载官方版；游戏每更新一次，都要等 BPP 重新注入，再下载约 2.8 GB；每个版本在 R2 多存约 2.9 GB；注入只能在 Linux x64 上跑。注入版已装的副本不迁移数据，也收不到提示。
- **兼容模式与预适配 interop。** Android App 首次发布前曾计划：游戏更新后、适配版本发布前，由 watch 工作流发布预适配 interop，用户可以主动选择用它启动；mod 关闭上传，把对局记成 History-Only Run。发布前就去掉了。它要 mod 在 Android 上带一套上传开关。Android Host 会成为 History-Only Run 的第二个写入方（另一个是 installer 的 V5 导入，[ADR 0006](0006-v6-data-root.md)），History 要为它特别显示，每次启动还要关闭遗留的 active 行。Android 发布密钥还要进 watch 工作流的签名 job。公开桶里也要长期留着不进平台清单的预适配记录。
- **游戏代码不同时也用最新发布的 interop 启动。** 模拟器上每次都在启动时闪退（[ADR 0016](0016-one-game-compatibility-rule.md)）。
- **B2：直接用 FusionCore 与 BepInEx Fusion。** FusionCore 是 GPL-3.0，复制它的代码会让 Android App 也必须用 GPL。它用自己 fork 的 BepInEx，`BazaarPlusPlus.Android` 要从 MelonLoader API 迁过去，并跟着一个贡献者很少的上游走。
- **B3：TAP-APIA 的路线。** 它在预编译的基线 APK 上改二进制 Manifest、追加 dex，不从源码构建，许可与源码状态都不清楚。MelonLoader 兼容层套在 BepInEx 上，两层加载器每次升级都可能断。它用前台服务、心跳和 wake lock 防止系统杀进程，更耗电。
- **C：自带引擎运行 Mac 版（iOS 的做法）。** Mono 解释器执行游戏逻辑，CPU 负载与耗电明显高于 IL2CPP。官方已经有 Android 版，这条路不值得。
- **interop 在设备上生成。** 锁定的 Loader Release 不带生成器（没有 `Il2CppAssemblyGenerator`，也没有 Cpp2IL）。就算带，首次启动也要灰屏几分钟。换成带生成器的 Loader Release 时再重新考虑。
- **interop 包放进版本目录。** 每个版本都要重传约 15 MB。
- **interop 包做成 aapt2 生成的资源 APK，用 APK 签名保护。** 普通 zip 就被接受。aapt2 的输出不保证跨版本逐字节相同，内容寻址就靠不住。
- **interop 用 minisign 签名，或由 Android App 自己验证 Managed Payload 的签名。** API 29 没有 Ed25519，要引入 BouncyCastle 或再写一份 Updater 已有的实现。RSA 签名由系统直接验证。
- **一个产品版本只适配一个游戏。** 游戏版本分散又没有强制更新，装着另一个来源或另一个版本的用户总有一部分用不了 BPP。
- **每个游戏版本一个锁键（`android-<versionCode>`），维护任意多个 build。** 锁的校验、写入、告警、快照目录和 `InteropPath.props` 都假设键是固定的。每个来源只需要最新的 build，旧 build 的用户可以从同一来源更新。
- **Managed Payload Manifest 加 `game` 行，由 Updater 按游戏换入。** Updater 也是非托管载荷。它的字节一变，桌面与 Android 的 `nonManagedPayloadDigest` 都会变，每个已装客户端都要手动更新。旧 Updater 还会拒绝带 `game` 行的清单。
- **Android App 只在运行时变化时才发布，或用独立的版本号。** 清单、下载页与提升的校验都假设 Android App 的版本就是产品版本，携带版本也会过期。按运行时摘要提醒，就能得到同样的效果。
- **Android 进 `latest.json` 的 lockstep 集合。** Android 的节奏受游戏更新牵制。它跳过的任何版本都会让 `latest.json` 停住，反过来卡住桌面热修。

## 代价

- 游戏一更新，适配它的产品版本发布之前，这个来源的用户只能原版启动。一个来源的旧版本也用不了 BPP，用户要先更新游戏。
- 每个来源每次发布都要多一次编译、一次模拟器验收、一份 interop 声明。首次启动要把携带的文件解压到内部存储。
- master 对某个来源编译不过时，发布停止。删除一个来源要先发布新的 Android App。
- Play 每次更新，都要有人从设备上取 APK。
- 游戏的登录状态与下载的内容在 Android App 里另存一份。第一次用 BPP 启动要再登录一次，游戏内容也要重新下载。
- Play 游戏服务在 Android App 里不可用：`PlayGamesSdk.initialize` 拿到的 Context 不是 `Application`，会抛异常，游戏照常进入主菜单。Play 结算没有验证，购买在官方 App 里完成。
- Android App 依赖 LemonLoader 的部署细节。换 Loader Release 时，要重新验证"Android App 管理 LemonLoader 的部署状态"一节。
- 游戏存储在内部存储里。没有 root 时，只能用 `run-as` 或诊断导出读取。
- 平台清单要长期保留顶层的旧字段。
- 不可信的启动记录不关闭上传。Mods 换入失败或用户回退到旧的 Android App 时，旧 Mods 会在新 interop 上运行并照常上传。桌面版有同样的风险。
- 只改启动器代码的 Android App 版本，不会提醒用户更新。
