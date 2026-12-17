# 视觉规范

installer、bazaarplusplus.com 与 Android App 共用一套设计系统：跨端设计真源（token、品牌手册、文案规范、品牌标志与游戏内 Kit 贴图）放在仓库根目录的 `design/`，独立可发布的 React 19 + Tailwind 4 Web UI Kit（`@bazaarplusplus/ui`）放在 `packages/ui/`，取值不在本文重复。完成度以 Linear、Steam 与 Discord 客户端为参照。OBS 叠加层的直播画面暂时保持原有样式，不在本规范范围内。

游戏内面板的规则见 [`design/README.md` 的 In game 一节](../design/README.md#in-game)。

## Android App 的启动器

Android App 是启动器，规格见 [`design/components/Launcher/README.md`](../design/components/Launcher/README.md)。

[组件文档](https://ui.bazaarplusplus.com)（`bazaarplusplus-ui-docs/`）提供可操作的组件示例、设计变量与源码，是设计系统的在线预览入口。

## 设计系统在哪里

| 内容 | 唯一的编辑源 | 产品里怎么用 |
|---|---|---|
| 颜色、间距、圆角、尺寸、阴影、动效、字体栈、字号 | `design/tokens.json` | `just design::build` 生成 `packages/ui/styles/tokens.css`（导出为 `@bazaarplusplus/ui/tokens.css`）和 Tailwind v4 `@theme inline` 桥 `packages/ui/styles/theme.css`（导出为 `@bazaarplusplus/ui/theme.css`），installer、site 与 ui-docs 直接 `@import`；产品颜色、间距、圆角、尺寸和字号另外生成 Android App 的 `res/values/bpp_tokens.xml` |
| 共享 `bpp-*` 组件样式（`@layer components`） | `packages/ui/styles/primitives.css` 与 `packages/ui/styles/game.css` | 通过 `@bazaarplusplus/ui/styles.css`（或按需 `primitives.css` / `game.css`）在 installer、site、ui-docs 及外部项目中 `@import` |
| Web 组件库（通用原语与 The Bazaar 游戏组件） | `packages/ui/`（`@bazaarplusplus/ui` 与 `@bazaarplusplus/ui/game`） | installer、site、ui-docs 通过 workspace 依赖引入，外部项目通过公开 npm 安装；见 [ADR-0026](adr/0026-standalone-ui-and-runs-packages.md) |
| 英雄与对局结果 | `design/tokens.json` 的 `hero-*` 生成 `packages/ui/src/game/hero-colors.g.ts`。`@bazaarplusplus/ui/game` 解析英雄名、别名、颜色和对局结果分档 | `HeroBadge` 用 CSS 变量，图表和分享图用 `heroColor` 的十六进制值。`runOutcomeTier` 只给已完成的对局分档。网站图鉴测试按分析器的 `contracts/v6/hero-aliases.json` 校验别名 |
| 决策路径的每日界面与交互 | `packages/ui/src/game/Decisions.tsx` 的 `DecisionReplay`、`packages/ui/src/game/RunReplay.tsx` 的 `RunReplay` | 网站、安装器和组件文档渲染同一组件。`@bpp/runs` 的 `buildDecisionReplay` 投影决策与拜访顺序，切换语言时只需调用结果的 `presentation()` 更新英雄名和卡名。见 [ADR-0026](adr/0026-standalone-ui-and-runs-packages.md) |
| 游戏原生图标、英雄头像与徽章 | v4 卡牌目录的 `icons`、`heroes`，由 `bazaarplusplus-installer/src-tauri/card-catalog/` 提取 | `CardCatalog` 提供 `icon` 和 `heroIcon` 查询；组件文档随示例固定一份素材快照；见 [ADR-0020](adr/0020-card-catalog.md) |
| 视觉、对齐、动效与组件规则 | `design/README.md` 与 `design/components/*/README.md` | 全部产品与 `@bazaarplusplus/ui` |
| 文案：语气、术语表、大小写与标点、句式 | `design/writing.md` | installer 的 `src/i18n/messages.ts` 与 site 的 `src/content/site-copy.ts` |
| 游戏内颜色 | `design/tokens.json` 的 `ingame-*` | `just design::build` 生成 mod 桌面 UI 与 Mobile UI 的 `InGameTheme.g.cs`，以及 Core 赞助者富文本所需的 `BPPSupporterAttribution.Colors.g.cs` |
| 启动图标 | `design/assets/Logos/app-icon.png` | `just design::launcher-icon` 生成 Android App 自适应图标 |
| 品牌标志 | `design/assets/Logos/bpp-mark.svg` | `just design::build` 复制到 installer 的 `static/brand/`；site 页头使用现有的 `public/bazaarplusplus-icon.webp` 应用图标；Android App 用生成的矢量图 `res/drawable/bpp_mark.xml`；server 的验证码邮件用生成的 PNG `bazaarplusplus-server/src/modules/email-mark.g.ts` |

## 改动流程

- 改 token 或标志：改 `design/` 里对应的文件，运行 `just design::build`，提交所有变动的生成文件，包括 UI 包的 CSS 与 `hero-colors.g.ts`、模组的 C# 文件、Android 资源和品牌标志。`just design::check` 会拦下过期的生成文件。`just ui::check` 的样式规则见 [`design/README.md` 的 Typography 一节](../design/README.md#typography)。
- 同一个变更里跑 `just ui::check ui::test ui::pack-check`，以及 installer、site、ui-docs（改动 token 时还需 Android App、mod 与 server）的 check 和 test；installer 的外壳快照（`src/__shell_snapshots__/`）用 `BPP_UPDATE_GOLDENS=1` 重新生成并逐个核对。
- 组件里不写颜色、字号或尺寸字面量：共享组件样式写在 `packages/ui/styles/` 的 `@layer components` 内；页面布局用 `var(--bpp-*)` 或 `@bazaarplusplus/ui/theme.css` 映射出的增量 Tailwind v4 工具类（见 [`packages/ui/README.md`](../packages/ui/README.md#with-tailwind-css-v4)）。
- 改了 `packages/ui/` 就跑 `just ui::check ui::test ui::pack-check` 以及 installer、site、ui-docs 的 check 与 test；`packages/ui/test/styles-classes.test.ts` 与各产品的 `bundle-classes` 测试会拦下样式表里未定义的 `bpp-*` 类名。

## 约定

规则全文在 `design/README.md`，这里只列最常被问到的几条：

- **单一深色主题，层级靠填充而不是阴影。** 阴影只给弹窗、菜单、提示这类浮层。
- **琥珀色只做强调；状态是"圆点 + 文字"。** 颜色是第三个信号，不能单独承载含义。
- **一套刻度。** 字号、间距、控件高度、行高、图标尺寸和圆角都只能取 token 里的值，不在刻度上的值就是错的。
- **让布局去解释。** 每个东西只有一个标签，不加重复标题、提示或描述的第二行。
- **每个元素都对齐到一条共享的边、中线或基线**，不靠目测。
- **字体用系统 UI 字体，不从 CDN 加载**，大陆网络也能正常显示。
- **每类组件只有一个实现。** 两个产品都用的组件放在 `packages/ui/`（`@bazaarplusplus/ui`）；只有一个产品用、或要读产品数据的组件（installer 的 Toast、ConfirmDialog，site 的 PageLayout）留在该产品里，并用组件库拼出来。英雄名、英雄颜色、对局结果分档、卡牌目录、游戏术语和整局回放的接入两端相同，放在 `@bazaarplusplus/ui/game` 里（[ADR-0026](adr/0026-standalone-ui-and-runs-packages.md)）。页面不手写按钮样式，不复制类名字符串。

## macOS 标题栏

installer 的标题栏规格（macOS 覆盖式标题栏与 Windows 无边框窗口）见 [`design/components/TitleBar/README.md`](../design/components/TitleBar/README.md)。
