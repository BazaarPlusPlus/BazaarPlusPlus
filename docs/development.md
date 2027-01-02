# 开发命令

根目录 `justfile` 是开发、验证和产品发布的统一入口，只转发给各项目已有的工具链和脚本。在仓库任意目录执行 `just` 按项目分组列出命令，不会构建或发布。本文只记录命令列表和 `--help` 说不出来的约定。

## 新 clone 与本地配置

先装好下文的语言工具链，再在仓库根目录执行：

```bash
just setup
just doctor
```

配置文件、分节和取值写法都由 `bun scripts/workspace.ts --help` 说明。它说不出来的约定：

- 配置目录（默认 `~/.config/bazaarplusplus`）由同一台机器的所有 clone 共用，必须放在任何 checkout 之外。新机器要单独恢复这个私有目录，以及游戏、平台工具链和系统证书；Git clone 不带这些东西。
- `config.toml` 按用途组织为 TOML table（如 `[server]`，字段写作 `KEY = "value"`），所有值都是单行字符串，数字标识符和空值也要加引号。`analyzer` 分区可以省略：程序提供默认状态目录和运行参数，只在需要覆盖机器路径、运行预算、内存或线程数时填写。已有状态目录要保留 `BPP_DATA_ROOT` 覆盖或先迁移数据；仅恢复配置不会恢复分析数据。
- 只改 `config.toml`。server 与 bot 的 `.dev.vars` 和 analyzer 的 `.env` 是它的受管理副本；改完配置运行 `just setup --skip-deps`，或者直接用会自动刷新副本的 `just server::dev`、`just bot::dev`、`just analyzer::cli <command>`。直接跑 bun/uv 命令读到的是当前副本，不会刷新。
- Cloudflare 的可写 token 只有一把：操作员 token（`[cloudflare] CLOUDFLARE_API_TOKEN`），必须是 Account API Token（`release/storage/r2-store.ts` 和 analyzer 的 `object_store.py` 只在 `/accounts/{account_id}/tokens/verify` 校验），权限是 R2 读写所有桶，加 Wrangler 部署需要的权限。本机发版、部署和需要写入的工作流都用它（用途见 `release/github-secrets.json`）。只取游戏程序集的 CI job 优先用只读的 `CLOUDFLARE_CI_READ_TOKEN`，它直接在 GitHub 的仓库和 Dependabot 两处注册，没有本地来源；Dependabot PR 会执行依赖更新带进来的代码，所以不给它注册操作员 token。R2 的 S3 密钥对不单独保存：Access Key ID 是 token 的 id，Secret Access Key 是 token 值的 SHA-256，`release/storage/r2-store.ts` 与 analyzer 的 `object_store.py` 自己推导。账号 ID 不是 secret，本地唯一来源是 `[cloudflare] CLOUDFLARE_ACCOUNT_ID`。
- GitHub secrets 和变量按 `release/github-secrets.json` 同步：`just secrets-check` 只列名字，`just secrets-sync` 把本地有值的项通过 `gh` 写上去（值走 stdin，不打印）；人工步骤只剩造 token、导出证书和放入镜像服务器的 SSH 私钥，见[产品发布](release.md#github-actions-发版)。
- `doctor` 只是清单：退出成功不代表远端权限、签名密码或服务可用。

### 游戏程序集

桌面 mod 对照快照锁 `bazaarplusplus-mod/build/game-libs.lock.json` 指向的 Game Assembly Snapshot 编译（词条见根 `GLOSSARY.md`，决定见 [ADR 0004](adr/0004-snapshot-lock.md)）。`bazaarplusplus-mod/build/ManagedPath.props` 优先采用已下载的锁定快照，也可复用版本与锁条目一致的本机 Steam 安装。新 clone 在 `just setup` 之后执行一次：

```bash
just mod::fetch macos online      # Windows 用 windows
```

它按本平台的 online 锁条目解析 Managed 目录并打印出来：本机 Steam 安装的 `globalgamemanagers` 版本串与条目一致、Managed 目录 sha256 也一致时直接采用；否则从私有存储取包到 `bazaarplusplus-mod/game-libs/`，这一步需要 `[cloudflare]` 的操作员 token（`release` profile），写作 `just with-config release just mod::fetch macos online`。两边都不满足时报错并列出锁和本机的两个版本串：切换 Steam 分支、等锁更新，或显式传 `-p:ManagedPath=...`。没有凭据的外部贡献者只能对着 online 构建；staging 和 ptr 条目只要求云端能取到。linked worktree 里没有 `game-libs/`（被 git 忽略）时，`ManagedPath.props` 改用主 checkout 的 `bazaarplusplus-mod/game-libs/`，桌面和 Android 构建都不必在每个 worktree 里重新取包。

它说不出来的约定：

- 显式 `-p:ManagedPath`（或 `config.toml` `[machine]` 的 `BPP_MANAGED_PATH`）绕过锁解析，但只是换一种取包方式，不是换一套程序集：`mod::check` 里的 `lock-check` 对 `BPP_MANAGED_PATH`（未设时为 `ManagedPath.props` 解析出的目录）核对，版本串被某个锁条目记录而 sha256 不一致即失败，不被任何条目记录只告警，只写在命令行上的 `-p:ManagedPath` 不经过这项核对；`release::prepare` 则直接拒绝不对应任何锁条目的目录。
- 锁条目为空时 `mod::lock-check` 和 `release::check` 只告警；构建仍须解析所选渠道的锁条目，不会借用其他渠道的条目。
- Linux 没有本机 Steam 安装，`ManagedPath.props` 默认取 macos 锁条目。云端 Claude session 由 `.claude/hooks/session-start.sh` 在启动时执行 `just mod::fetch macos online`，凭据来自云端环境变量 `CLOUDFLARE_API_TOKEN` 与 `CLOUDFLARE_ACCOUNT_ID`；只编译 macOS 这一份程序集，Windows 程序集上的差异仍由 CI 的 Windows lane 发现。
- installer 的 Rust 代码在 Linux 上也能编译并跑 `installer::check`、`installer::test`，前提是装好 [Tauri 的 Linux 系统依赖](https://tauri.app/start/prerequisites/)（云端由环境的 setup script 安装）。只在 macOS 或 Windows 上用到的代码要按平台加 `cfg`，否则 Linux 上的 Clippy 会报未使用；靠文件权限位制造失败的测试在 root 下用 `test_support::permission_bits_are_bypassed` 跳过。macOS 与 Windows 的实际行为仍由 CI 的对应 lane 验证。
- 锁只通过 PR 推进。桌面条目由 `.github/workflows/steam-snapshot-watch.yml` 自动采集，它定时按渠道比较 Steam buildid 和锁，有实际变化时开 PR 并把 Mod 检查结果写进正文，由人合并。手动采集用 `just mod::steam-capture <platform> <channel>`，不需要本机安装游戏（[ADR 0004](adr/0004-snapshot-lock.md)）。没有 Steam 登录时，在挂了对应 Steam 分支的机器上 `just mod::snapshot`。两种方式都要再 `just mod::publish <platform> <channel>` 上传私有存储，然后提交锁文件。
- Steam 凭据由操作员提供，存在配置目录的 `keys/`：`just mod::steam-login` 在终端登录并写入 `steam-snapshot-login.json`；`steam-beta-passwords.json` 是一个 JSON 对象，键是 Steam 分支名，值是访问代码。`just secrets-sync` 把它们写入 `steam` GitHub Environment，这个 Environment 只允许 `master` 部署。任务报告登录或访问代码被拒绝时，更新对应文件并重新同步。
- Android 每个来源一个键：`android-publisher`（发行商 APK）与 `android-play`（Google Play），快照是 Interop Snapshot（[ADR 0004](adr/0004-snapshot-lock.md)）。`just with-config release just mod::fetch android <publisher|play>` 打印 interop 目录，并把 Loader Release 解到 `game-libs/loader-<tag>/`；Android 工程导入 `bazaarplusplus-mod/build/InteropPath.props` 取 `InteropPath` 与 `LemonLoaderPath`，默认用 `android-publisher`，设环境变量 `BppAndroidSource=play`（或传 `-p:BppAndroidSource=play`）改用 Play 的条目。推进通常由 `android-apk-watch.yml` 完成（[发布文档](release.md#android-发布顺序)）；手动推进时 `just mod::snapshot-android <base.apk> [<split.apk> ...]` 按 `versionName` 写入对应的键，沿用这个键（为空时用另一个 Android 键）的工具链，只在 Linux x64 上生成 interop；在其他主机上要传 `--interop <dir>`，用对同一组 APK 生成好的目录。Cpp2IL 用发布页的 Linux 二进制，并对照 GitHub 资产摘要核对。之后 `just mod::publish android <publisher|play>` 上传 interop、官方 APK 与工具链（APK 约 2.8 GB，一次流式上传），再提交锁文件。interop 归档以目录摘要为键而非自身摘要，所以 publish 会把已存的归档读回核对，内容不符就替换；macOS tar 若不带 `COPYFILE_DISABLE=1` 会把扩展属性打成 `._` 成员，Linux 上解出来就是多余文件，摘要随之改变。
- 单独升级 Android 工具链用 `just mod::bump-android-toolchain <tag>`。命令校验 GitHub Release 的 Loader 和 Patcher，存入私有 R2，再一起更新所有非空 Android 锁条目，保留原 interop。
- `just mod::clean-game-libs` 列出当前工作树里锁文件未引用的快照、工具链和输入文件及可回收字节数。确认后加 `--apply` 删除。

## 环境与依赖

根目录对前端生态启用了白名单 Bun Workspaces（`packages/*`、`bazaarplusplus-site`、`bazaarplusplus-installer`、`bazaarplusplus-ui-docs` 共用根 `bun.lock` 与 `overrides`，见 [ADR 0026](adr/0026-standalone-ui-and-runs-packages.md)）；`bazaarplusplus-server` 与 `bazaarplusplus-bot` 因依赖 Vitest 4 + `@cloudflare/vitest-pool-workers` 仍各自保留独立 `bun.lock`。Bun 负责 JS/TS 开发工具链；Cloudflare Worker 仍由 workerd 执行。各目录的 `bunfig.toml` 让依赖 CLI 的 Node shebang 也通过 Bun 运行，并关闭自动加载 `.env`，由 workspace profile 和框架各自读取配置。测试仍用 `bun run test` 调用 Vitest。

| 范围 | 版本来源 | 安装依赖 |
| --- | --- | --- |
| just | 本仓库用 `just 1.58.0` 验证 | macOS `brew install just`；Windows `winget install --id Casey.Just --exact` |
| 根发布工具、`packages/*`、installer、site、ui-docs | 根 `package.json` 的 `packageManager` 与 `engines`；installer 声明相同版本 | 根目录 `bun install --frozen-lockfile`；site 和 ui-docs 另需 `bun run playwright install chromium`（`site::e2e` 和 `ui-docs::test` 需要） |
| server、bot | 与根 `package.json` 相同的 `packageManager` 与 `engines`，`scripts/workspace/workspace-topology.test.ts` 校验各处一致 | 各自目录 `bun install --frozen-lockfile` |
| mod | `bazaarplusplus-mod/global.json`；快照锁指向的游戏程序集，见[游戏程序集](#游戏程序集) | .NET restore |
| installer Rust | `bazaarplusplus-installer/rust-toolchain.toml`；[Tauri 系统依赖](https://tauri.app/start/prerequisites/) | locked Cargo |
| analyzer | `bazaarplusplus-analyzer/.python-version`、uv | analyzer 目录 `uv sync --locked` |
| Android App | `bazaarplusplus-android/toolchain.lock.json`（JDK、AGP、SDK）、Gradle wrapper | JDK 由 `JAVA_HOME` 指定；Android SDK 由 `ANDROID_HOME` 或 `local.properties` 指定，装好锁定的 platform 和 build-tools；Gradle 依赖由 wrapper 下载 |

Windows 在 Git Bash 中执行 just，`bash`、`just` 和语言工具链都要在 PATH 上。`justfile` 的 shell 保持 Bash：参数转发依赖 Bash 的位置参数。正式包的平台工具链和签名材料见[产品发布](release.md)。

### 根工具

根工具是 `release/`、`scripts/`、`.github/scripts/`、`design/`、`bazaarplusplus-mod/scripts/` 和 `.agents/skills/*/scripts/` 里的 TypeScript。它们共用根目录的一套工具链：`tsconfig.json`（严格类型检查）和 `vite.config.ts`（`lint` 块拦住绕过类型检查的写法，`fmt` 块管格式，`test` 块定义测试项目）。根目录的 lint 和格式化覆盖除各 `bazaarplusplus-*` 项目（`bazaarplusplus-mod/scripts/` 除外）、`packages/ui` 和 Markdown 以外的所有文件，包括 `design/`。门禁是 `just commands-check` 和 `just release::test`。

项目自己的脚本留在项目里，用项目的门禁，例如 installer 的 `scripts/`：Bun 也直接运行它们，所以 `bazaarplusplus-installer/scripts/tsconfig.json` 继承根目录的编译选项。`bazaarplusplus-mod/scripts/` 是现有 mod 驱动脚本的例外，新增跨项目 TypeScript 脚本放在根目录的 `scripts/` 或 `release/`，不放入 C#/.NET 项目目录。

根工具、packages/ui、installer、site 和 ui-docs 用 Vite+（`vp`）：`vp check` 一次跑格式、lint 和类型检查，`vp test` 跑 Vitest，`vp build` 构建，`vp pack` 打包 `@bazaarplusplus/ui`；oxlint 和 oxfmt 的版本由 `vite-plus` 固定。server 与 bot 仍直接用 oxlint、oxfmt 和 Vitest 4，因为 `@cloudflare/vitest-pool-workers` 还不支持 Vite+ 自带的 Vitest 5（[ADR 0017](adr/0017-vite-plus.md)）。各项目使用同一组格式选项，只有忽略路径不同。选项写在三处：`scripts/web/web-vite.ts` 的 `webFmt`（packages/ui、installer、site、ui-docs 共用）、根 `vite.config.ts` 的 `fmt` 块、server 与 bot 的 `.oxfmtrc.json`。`scripts/workspace/workspace-topology.test.ts` 检查三处的格式选项是否一致。

- Bun 直接运行 `.ts` 文件，没有单独的构建步骤，语法与 import 约束由根 `tsconfig.json` 与 `vite.config.ts` 强制。
- 新脚本按用途放：发布模块放 `release/`，开发者工具和共享 helper 放 `scripts/`（Android 设备工具在 `scripts/android/`，开发维护脚本在 `scripts/dev/`），只给 CI 用的放 `.github/scripts/`。测试和模块放在同一目录，命名为 `<模块>.test.ts`。
- recipe、构建文件和 workflow 按路径启动脚本。`scripts/workspace/script-references.test.ts` 检查这些路径是否存在。脚本改名或移动时，同步更新调用方。

## 验证

命令写作 `just <project>::<recipe>`（也可写 `just <project> <recipe>`）。recipe 在项目目录中执行，所以相对路径参数按项目目录解析。只改一个项目时用该项目的 `check` 和 `test`；`just check`、`just test` 不包含 iOS，遇到首个失败即停止。

- 全仓库门禁需要所有项目的工具链，mod 还需要快照锁能解析的游戏程序集；缺依赖时的失败不能当作通过。
- `installer::check` 已包含 installer 的测试，先跑 `check` 再跑 `test` 会把它们跑两遍。
- `mod::build` 只编译；部署进游戏要显式执行 `just mod::build --deploy`。macOS 部署通过 installer 的无界面 CLI 修复跳板，因此还需要 installer 的 Rust 工具链；普通 mod 编译不需要。含空格的参数整体加引号：

```bash
just mod::build "-p:ManagedPath=/absolute/path/The Bazaar/Managed"
```

### iOS

在仓库根目录单独运行 `just ios::check` 和 `just ios::test`。Ubuntu CI 使用 Python 3.11+ 和 C 编译器，未初始化 Mono 时跳过补丁校验，依赖 Apple 工具链或本地构建产物的测试按条件跳过。

模拟器和真机构建需要 Apple Silicon Mac、Xcode、带 iOS Build Support 的 Unity 和本地游戏。真机安装还需配置开发签名。按 [bazaarplusplus-ios 首次构建指南](../bazaarplusplus-ios/README.md#首次构建) 准备 Mono 和引擎后，运行 `just ios::build simulator` 或 `just ios::build device`。

## 依赖更新与云端检查

Dependabot 更新配置在 `.github/dependabot.yml`，普通版本更新的分组和节奏由配置维护，安全告警继续保留。自动合并由 `.github/scripts/dependabot-auto-merge.ts` 登记，必需检查由 GitHub 分支规则维护。Dependabot PR 通过现有检查即可自动合并，接受兼容问题在后续使用中发现和修复；TypeScript 与类型感知 lint 工具、Tauri 的 JS 与 Cargo 依赖仍可能需要配套调整。

Mod 的自动更新只开放测试工具白名单。编译期依赖同样可能改变游戏内行为，不能因为 `PrivateAssets`、补丁版本或 NuGet 版本号相同就认为兼容。游戏自带 DLL、生成器、publicizer 和随包运行库的维护遵循 [ADR-0010](../bazaarplusplus-mod/docs/adr/0010-compile-against-game-supplied-libraries.md)。机器人 PR 的实际差异还会经过 `.github/scripts/check-mod-dependency-update.ts`：允许测试工具版本修改，但生产锁文件或其他 Mod 文件变化必须转人工维护。

云端 Actions 按用途命名为 `CI /`（代码验证）、`Security /`（安全扫描）、`Delivery /`（发布部署）和 `Operations /`（后台任务与依赖维护）。代码验证由 `.github/scripts/checks-scope.ts` 的 `classifyChanges` 选择项目，`planRun` 决定是否附加快照兼容性和性能检查；`.github/workflows/checks.yml` 执行计划，汇总消费同一份范围清单并显示本次计划验证的内容。PR 比较 merge-base 到 head，master push 比较 before 到 after，删除与重命名的新旧路径都参与分类。项目自己的命令 recipe 只选择本项目及根工具；已识别的仓库元数据、非契约文档、`design/**/*.md`（非删除）及仅由根工具使用的 `release/` / `scripts/` 模块只选根工具。未知共享输入或无法取得可靠 diff 时仍全量验证。跨项目契约扩展到消费者；未登记的源码依赖（含 `release/`、`scripts/` 与 `design/` 的传递导入）由根工具测试阻止规则漂移。

Site 的 `site::ci` 在同一次验证中复用构建产物：部署预检和浏览器测试检查的是同一份 `dist`，独立的本地 preview 和 e2e 仍先构建。`deploy-site.yml` 在 `master` push 的预览部署只执行 `site::build`，手动部署执行 `site::check site::test`；`deploy-ui-docs.yml` 直接部署生产，push 和手动都执行完整的 `ui-docs::check ui-docs::test`（含 Playwright E2E）。

Android App 的 `android::ci` 在同一次 Gradle 调用中完成 `check` 和 `test` 的任务，省去第二次启动与配置；本地仍可独立执行这两个门禁。

成员（`author_association` 为 OWNER、MEMBER 或 COLLABORATOR）的 PR 通常由本地验证。改动 `bazaarplusplus-ios/` 时仍运行 `ios` 检查，其中的 Markdown 和 just 文件还会触发根工具检查。改动命中 `.github/scripts/checks-scope.ts` 的 `CONTRACT_BOUNDARY_PREFIXES` 时，云端仍在 Ubuntu 运行 `release` 工具检查。修改 `VERSION` 的发布 PR 全量验证。Dependabot、自动化和外部贡献者的 PR 按改动范围选择项目。

`Checks summary` 要求分类成功，且所有选中的 job 真正成功；未选中的不阻塞，选中后失败、取消或意外跳过会阻塞。Mod 的共享源码、测试与构建输入仍验证 Desktop Host 和 Android Host；只有桌面 Host 的 C# 源码改动不选择 Android，桌面目录中的共享图片和 JSON 仍选择两种 Host。任何项目的 Markdown 改动都选择根工具，由 `scripts/workspace/docs-hygiene.test.ts` 检查链接、锚点和行号引用；`mod-macos` 在 `ubuntu-latest` 上使用 macOS 游戏快照执行检查，包括 Mod 自己的文档约束测试，删除根文档或 `design/` 文档时只触发根工具、Installer 前端和 `mod-macos` 的链接与路径引用检查。Installer 前端只消费已提交绑定，原生输入在 macOS 重新生成绑定并检查 diff，依据见 [Installer ADR 0004](../bazaarplusplus-installer/docs/adr/0004-tauri-specta-command-bindings.md)。Windows 的触发提高到构建、依赖、工具链和显式 Windows 路径等输入变化；具体路径由分类器维护。普通共享源码中仅 Windows 生效的问题，允许推迟到发布验证发现。

staging/ptr 的 CompatCheck 编译只在 Snapshot Lock 更新、手动检查和桌面发布前执行；墙钟性能测试只在手动检查和桌面发布前执行，退出日常云端门禁。手动入口可按 scope/platform 显式选择平台并执行扩展检查，生成 `Manual checks (<scope>/<platform>)`，不能替代 PR 的 `Checks summary`。不可靠 diff 的自动运行保守补齐双平台及兼容检查。安全扫描（`codeql.yml`）由 `.github/scripts/codeql-scope.ts` 按改动语言独立裁剪，汇总为 `CodeQL summary` 门禁，每周定时全量扫描两种语言；`dependency-review.yml` 独立运行，不参与范围裁剪。

`checks.yml` 的 `master` push 仅在缓存键相关路径（Installer Rust、Android Gradle 包装器与脚本、Mod NuGet 锁文件）变化时触发，避免合并后重复执行已在 PR 通过的检查，同时保持 `master` 缓存预热；选中的 Installer 原生 job 保存 Rust 缓存，其他事件只恢复缓存。Windows 因较少运行可能遇到冷构建，接受这一代价以避免每次共享源码修改都运行两个原生工具链。Installer 步骤耗时直接写入各 job 摘要，不再通过独立报告 job 阻塞合并。严格 Rust API 文档编译放到发布验证，普通源码检查保留编译、lint、测试和绑定检查。

源码检查不替代实际运行和发布验收。Mod online 编译与测试不能验证 Unity/Mono 或设备加载；Android 检查仍须取得 Interop Snapshot 与 Loader Release。本地 `mod::check` 与 `mod::test` 不编译 Android Host，共享代码改动仍需另跑 Android 验证。Android App 的 lane 只做 lint、两个 APK 的构建和 JVM 单元测试，不需要游戏文件或私有存储凭据；App 能否加载游戏，仍要在开发机的 arm64 AVD 上验证（见下文“Android 冒烟”）。正式发布在所选平台执行完整 Mod 验证，桌面还执行性能与 staging/ptr 检查，Installer 的发布构建执行完整原生验证；`dry_run` 仅准备 Payload。具体流程见 [产品发布](release.md)。运行时依赖升级仍要验证实际启动与受影响功能。

游戏程序集快照只存在于私有存储，不进公开仓库或 Actions cache。Mod job 优先使用只读的 `CLOUDFLARE_CI_READ_TOKEN`，没有时才用 `CLOUDFLARE_API_TOKEN`，另需账号变量 `CLOUDFLARE_ACCOUNT_ID`；Dependabot 只注册只读 token。被选中的仓库内 job 缺凭据会失败。fork PR 保留明确的跳过例外，汇总说明未验证游戏兼容性；合并前仍需本地验证证据，不能把跳过当作通过。

配置静态检查不能证明机器人已经成功更新锁文件；工具链升级后需查看 Dependabot 的实际更新日志，尤其是它的包管理器支持范围尚未覆盖仓库所用版本时。新的 CI 检查需在 GitHub 首轮成功后再设为必需检查。

自动合并工作流只执行目标分支的可信脚本，通过 API 读取 PR 数据，不执行 PR 代码。仓库须开启 auto-merge 和 Actions 审批权限；分支规则继续执行审批和必需检查要求，脚本不再重复维护检查清单。GitHub 原生 auto-merge 等待这些要求满足，不使用管理员绕过。工作流摘要显示跳过、等待合并或已合并的结果。

组织策略禁止 Actions 审批时，符合条件的 PR 仍可登记 auto-merge，但保留人工 Approve；组织管理员放开该权限后才可自动审批。两种情况均不取消审批或 CI 要求。

## Android 冒烟

### 本机矩阵与登录准备

`just setup-device` 准备常驻 Android AVD，并验证每台设备的游戏账号仍能自动登录；支持的宿主、seed 镜像、设备名字、尺寸、端口和参数以 `bun scripts/android/setup-device.ts --help` 为准。macOS Apple Silicon 使用原生 ARM64 镜像；Windows x64 使用带 ARM64 转译的 x86_64 镜像，先检查转译能力，再验证实际游戏和 BPP。为了性能，同一时间只运行一台模拟器：init 在有模拟器运行时不启动，手机可以保持连接。init 为部署指定目标 serial；后续 `just android::*` 设备命令、`just mod::android-*` 和 walkthrough 在多设备连接时要设置 `ANDROID_SERIAL`，目标不在线就报错，不回退到另一台。未指定时只接受唯一一台设备，walkthrough 还核对 AVD 名字。`just list-devices` 只显示配置和上次结果，不证明当前登录仍有效。跨设备的界面走查是用户调用的 `/walkthrough`（`.agents/skills/walkthrough/`）：逐台到达各个界面并截图，生成本地 HTML 网格，命令见 `just walkthrough --help`。History 需要对局数据时，用 `just history-sample <desktop|android>` 从云端取最近的几局，作为本机账号的仅历史对局写入；`clear` 把它们删除。命令先停止游戏，用法见 `--help`。

矩阵按 Mobile UI 的三个布局分支选设备：

| 布局分支 | Android AVD |
| --- | --- |
| 宽屏手机，游戏原布局 | `bpp_emu_20_9` |
| Screen Fill，HUD 留在侧边 | `bpp_emu_3_2` |
| HUD 上移，面板堆叠 | `bpp_emu_fold` |

近方屏 AVD 只是固定的屏幕形状，不模拟折叠铰链，矩阵不覆盖折叠。高密度、未知 DPI、16:9、16:10、4:3 和阈值两侧由布局单测覆盖，见 [Mobile UI](../bazaarplusplus-mod/docs/architecture/mobile-ui.md)。

每台 AVD 都按玩家的方式运行游戏：官方游戏加 debug Android App，从 App 的启动器点 Play 启动（[ADR 0012](adr/0012-android-app.md)）。退役的注入版 APK 不是玩家的流程；init 发现游戏的 `base.apk` 与锁里的 `apkSha256` 不一致时，卸载它，用 `adb install-multiple` 换装锁定版本的官方 APK（Play 版是 base 加 split）。init 每次都重装 debug App、推送 Development interop、部署当前源码的 mod，配置里有 `[game]` 账号时写进 App 的沙盒，然后点 Play，要求本次日志出现主菜单和随后的 hook 统计，并核对截图的尺寸和密度。没有 `[game]` 账号时，在模拟器窗口中登录。缺少的设备从关机的 seed AVD 复制磁盘，省去重新安装。已有设备保留数据：init 就地改写它的屏幕配置，使之符合矩阵；系统镜像不同的设备不能就地改写，init 停止，用 `--recreate` 删除它并重新从 seed 复制，它的数据和登录随之丢失。名字不在矩阵里的 AVD，init 不改名也不删除；镜像相同的可以用 `--seed` 当 seed，`just list-devices` 会列出它们。`bpp_emu_20_9` 装 Google Play 版（`android-play`），其余装发行商 APK（`android-publisher`）；换来源时 init 先卸载游戏，因为两个来源的签名不同。官方 APK、App 的运行时（`build/runtime`）和 interop 包（`build/interop-<source>.zip`）第一次要从私有存储取，命令见 `--help`。Development interop 跳过平台清单、Managed Payload 暂存、启动记录和 Updater 换入；要测这一段，按 `bazaarplusplus-android/README.md` 用 `dev-manifest-port`。

| 验证层 | 需要证明什么 |
| --- | --- |
| 源码 | 桌面与 Android Host 各自构建、测试 |
| 环境准备 | 三台 AVD 分别冷启动进入游戏主菜单；设备身份、原生显示配置和本次登录证据一致 |
| 布局与交互 | 在受影响面板上检查关闭按钮、滚动、卡牌检视、设置和触控区域；主菜单截图不替代面板验收 |
| 朝向与恢复 | 启动器在竖屏握持和横屏握持下都是竖屏；游戏从竖屏握持启动后转为横屏，两个横屏方向都可用，转到竖屏仍保持横屏；后台返回后重新布局。记录实际方向和 Unity safe area，内容不侧转、不裁切 |
| 全新安装 | 另用一次性 AVD；常驻的已登录设备只用于更新和日常回归 |

朝向是同一台设备上的场景，不为每个方向复制设备。改变朝向后等游戏稳定，再对该面板执行 `android-screen-check`。尺寸和 DPI 固定在 AVD 配置中，不用 `wm size` 或 `wm density` 模拟另一台设备。init 的回执、截图和日志在 mod 的 `artifacts/android/setup-device-<AVD>/`，含账号信息，不提交。

测试账号可以放在本机配置的 `[game]` 中，用 `just android::dev-login <serial>` 在指定设备的 debug App 里登录；字段、依赖和无凭据恢复验证选项见该命令的 `--help`。脚本发出一次性私有请求，launcher 按原有 Play 门禁启动，Android Host 在 Unity 主线程调用游戏自己的登录表单。认证和令牌存储由游戏负责；命令等当前进程认证完成且玩家资料已加载才成功。`setup-device` 共用这条流程，没有配置时等待手动登录。请求、结果和临时文件在结束时清理，过期请求不能自动启动游戏，Release App 不提供该入口。凭据留在 checkout 外的私有配置中，不同步到 GitHub，也不修改官方 App 的登录状态。

### 冒烟断言

Android 没有云端的设备 lane：当前托管 runner 未配置经验证的 ARM64 游戏运行环境，自托管一台常开、常登录的机器只为夜间冒烟不值。x86_64 镜像可以提供 ARM64 转译，但转译能力不等于游戏、LemonLoader 和 mod 已验证通过；本机仍以主菜单和 hook 证据验收。发版前的设备验证在开发机上做：一台经 `just setup-device` 准备好的 AVD，`just mod::android-smoke enabled` 构建、部署进 debug App、从启动器重新启动、抓取并断言；`just mod::android-smoke disabled` 不装任何 patch，必须在 hook 命中级失败，用来证明断言不是空过。同一时间只驱动一台设备。

断言分三级（注入成功、hook 命中、功能生效），定义在 `scripts/android/mod-loop.ts` 的 `verifySmokeDir`。三级分开，是因为前一级通过不说明后一级：DLL 加载了，patch 未必装上，patch 命中了标签未必写对。证据写进 `bazaarplusplus-mod/artifacts/android/smoke-<mode>/`（gitignored，含整机 logcat 和已登录账号的截图，不要提交，也不要原样贴进公开的 issue 或 PR）；`just mod::android-verify <目录>` 重算结论（路径按 `bazaarplusplus-mod/` 解析，最好传绝对路径），版本取自证据里的 `version.txt`，不受之后 `VERSION` 变动影响。三级只读版本标签和 hook 计数，不读主菜单；`android-smoke` 另外要求主菜单在超时内出现，登录过期卡在登录页的运行因此仍然失败。游戏 1.0.13113 在 `MainMenuScene` 加载之后十几秒才写版本标签，所以 `android-smoke` 等到主菜单之后有一条计入标签命中的 hooks summary 才抓取；`disabled` 不装 patch，只等主菜单。主菜单不产生记录，数据库行数只作证据。`observe` 只计数不写标签，必然在功能生效级失败。

## Git hooks

根目录 `lefthook.yml` 是唯一的 hook 配置，只有 pre-commit：按暂存文件的路径选择各项目的 check recipe。本地钩子只跑一组测试：`workspace` 任务执行的 `just commands-check` 最后会跑根目录工具测试（vitest 的 `tooling` 项目）；各项目的测试不在本地钩子里跑，由 CI 按同一套项目与共享契约映射执行。钩子因找不到命令或工具版本不对而失败时，先运行 `just doctor`：它核对 bun 和 uv 是否是检出锁定的版本，以及各项目的直接依赖是否与 `bun.lock` 一致。先在根目录执行 `bun install --frozen-lockfile`，再执行 `just hooks-install`。它把仓库级 `core.hooksPath` 指向 git common dir 下的 `hooks`，让 linked worktree 共用同一套 hooks，并覆盖全局 hooks 路径。

需要保存验证证据时，使用 `just verify <recipe...>`：桌面端可运行 `just verify mod::check mod::test mod::test-performance`，Android 可运行 `just verify mod::android-build mod::test-core`。每次运行在 `artifacts/verification/` 下生成独立目录，记录 SHA、工作区是否有改动、各步骤最终退出码和完整日志。只有进程和输出流都结束、退出成功且 HEAD 未变化，回执才标记通过；中断留下的 `running` 不能作为通过证据。回执不是缓存，未提交改动的结果也不能证明后续提交已验证。

Mod 的提交钩子负责 `mod::check`，经由 `verify` 保存结果；`mod::test` 和 `mod::test-performance` 由 CI 执行，需要本地证据时手动运行 `just verify mod::test mod::test-performance`。同一版本已由钩子完成的检查无需紧接着手工再跑；修改代码或 rebase 后重新验证。共享构建输出的检查串行执行。

`mod::test` 保留批量数据的数量、SQLite 调用次数和工作量断言；墙钟时间预算由 `mod::test-performance` 单独执行，避免与功能测试并发争抢资源。桌面、Core 和性能测试分别在 `bazaarplusplus-mod/artifacts/tests/` 下创建独立目录，保存 TRX；测试宿主崩溃时收集 blame 信息与小型转储。CI 无论通过或失败都会上传这些诊断和验证回执。失败时先查看本次证据，再决定是否重跑。

## 产品发布

发布命令、顺序、凭据和恢复见[产品发布](release.md)。发布命令不是 `check`、`test` 或 `mod::build` 的依赖。

## QQ 战绩 Bot

Bot 是独立部署，不随 Product Release 发布。本地配置由 `[qqbot]` 共用机器人凭据，`[bot]` 保存查询服务 token，并由配置工具投影到 server 和 bot；战绩不落库。命令、数据口径与部署验收见 [`bazaarplusplus-bot/README.md`](../bazaarplusplus-bot/README.md)。
