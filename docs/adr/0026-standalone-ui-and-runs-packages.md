# Web 共享代码分成 `@bazaarplusplus/ui` 和 `@bpp/runs` 两个包

网站、安装器和组件文档站都用 React 19、Tailwind 4 和 Vite+。它们要画同样的组件、卡牌、游戏术语和整局回放。网站从 Run segment 的 key 8 读消息，安装器从本地历史数据库读同一局的消息。两端要按相同的游戏状态、响应序号和战斗记录还原拜访与决策。外部项目也要能直接用这些组件。

## 决定

### `@bazaarplusplus/ui`

- `packages/ui/` 是公开 npm 包 `@bazaarplusplus/ui`。React 19 是 peer dependency。
- 它有三个入口：
  - `@bazaarplusplus/ui`：通用原语。
  - `@bazaarplusplus/ui/game`：The Bazaar 游戏组件，含卡牌、`CardCatalog`、`gameTerms`、`DecisionReplay`、英雄数据（`HEROES`、`heroName` 等）和 `HeroBadge`。
  - `@bazaarplusplus/ui/catalog`：Card Catalog 的数据读取，不依赖 React。发布工具和独立的 Bot 按源码路径引入 `packages/ui/catalog.ts`。
- 两端相同的游戏数据读取和游戏术语归 ui。产品不再自己把卡牌引用变成卡牌，也不再自己定义品阶、附魔和操作名。Card Catalog 的生产见 [ADR 0020](0020-card-catalog.md)。
- 只用原语的应用不会打包游戏组件和附魔特效着色器。
- 样式包在 `@layer components` 里，变量和类都带 `bpp-` 前缀。宿主的 Tailwind 工具类能覆盖组件样式，也不会和库的取值冲突。不用 Tailwind 的项目直接引入 CSS。
- 仓库里的消费者经自定义条件 `@bpp/source` 直接编译源码，不必先构建。发布前去掉这个条件。

### `@bpp/runs`

- `packages/runs/` 是私有 workspace 包 `@bpp/runs`。它持有 V6 Run 解码、Game Message Schema 和 Decision Path 投影。网站、安装器和组件文档站都用它。
- 每局只投影一次决策步骤和消息帧。结果的 `presentation()` 按语言生成战斗快照和卡名查询，切换语言时不重新投影。
- mod 持有本地事件行和 key 8 的写入契约。网站负责账户请求。安装器把 SQLite 经 IPC 返回的行转换成同一投影的输入。

### 两个包互不依赖

- ui 不依赖 runs。`DecisionReplay` 只依赖 ui 自己的结构化类型（`packages/ui/src/game/replay-types.ts`）。产品把 runs 的输出传给 ui。外部项目不装内部解析包也能用回放组件。
- runs 也不依赖 ui。`scripts/workspace/workspace-boundaries.test.ts` 检查两个方向。

### `design/` 和产品

- `design/` 只持有跨平台设计源（token、品牌、文案规范、组件规格和素材）和由它生成的文件。它服务 Web、mod、Android 和 server 邮件。组件代码和组件样式归 `packages/ui/`。
- 产品持有自己的数据（这一局、账户请求、SQLite 和 IPC）、路由、弹窗栈和产品文案。只有一个产品用的组件留在产品里。

### 根 Bun workspace

- 根 `package.json` 的 `workspaces` 是白名单：`packages/*`、site、installer 和 ui-docs。它们共用根 `bun.lock` 和 `overrides`，不再需要路径别名和 React 去重。
- server 和 bot 不加入。它们的测试依赖 `@cloudflare/vitest-pool-workers`，这个包只支持 Vitest 4，而根工具链用 Vite+ 自带的 Vitest 5（[ADR 0017](0017-vite-plus.md)）。它们各自保留 `bun.lock`。`scripts/workspace/workspace-topology.test.ts` 检查成员和锁文件。

## 否决的方案

- 两个产品各写一份组件：曾经如此。StatusPanel、Button 和 Dialog 的属性和行为已经分开。两个产品的技术栈相同，没有理由维护两份。
- `design/ui/` 源码组件库：曾经用过。它没有 `package.json`，产品用 Vite 别名和 tsconfig 路径把它编译进自己。决策投影同样放在根目录 `runs/`。放弃它的原因：
  - 外部项目用不了。它没有包边界、类型声明和样式导出，还耦合产品私有样式和指向 `runs/` 的相对路径。
  - 它没有自己的 `node_modules`，除 `react` 外不能有运行时依赖，各产品还要做 React 去重。
  - 改任何 React 组件都会触发 `design/` 的全平台检查。
  - 样式没有分层，Tailwind 工具类盖不住组件样式。只用原语的应用也要拉入游戏组件样式。
- 产品各自写卡牌目录和游戏术语：卡牌引用到卡牌的转换写了三遍，安装器写死了 CDN 地址。术语在网站、安装器和文档站各写一份，回放接入写了两遍。
- ui 直接引入 runs：曾经这样接入回放。外部项目要装内部解析包才能用回放组件，所以改为结构化类型。
- claude.ai 的 Design System artifact：`design/design-system.json` 和各组件的 `preview.html` 只给外部工具做预览。真实运行、持续测试的组件文档站 `bazaarplusplus-ui-docs/` 取代了它。
- 发布到 GitHub Packages：最初的发布目标。安装要认证，外部项目在新机器上装不上，所以改为公开 npm。

## 代价

- `@bazaarplusplus/ui` 是公开包。改它的导出或样式类名会影响外部项目，要按版本号发布。
- 改 ui 或 runs 的接口时，installer、site 和 ui-docs 都要跑检查。
