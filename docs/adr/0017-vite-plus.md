# 根工具、`packages/ui` 和 Web 产品用 Vite+ 承载 JS 工具链

各项目原来各自安装 oxlint、oxfmt、Vitest 和 Vite，各有自己的 `.oxlintrc.json` 和 `.oxfmtrc.json`，工具版本也不一致。Vite+（`vite-plus`）把 Vite、Vitest、oxlint 和 oxfmt 合成一个 `vp` 命令，并固定这些工具的版本。为什么选 oxc 工具链，见 site 的 [ADR 0002](../../bazaarplusplus-site/docs/adr/0002-oxc-toolchain.md)。本记录只决定由谁提供这些工具。

## 决定

- 根工具、`packages/ui`、installer、site 和 ui-docs 依赖 `vite-plus`。名单是 `scripts/workspace/workspace-topology.ts` 的 `VITE_PLUS_PROJECTS`。版本固定到确切的发布号，各项目相同，由根 `package.json` 决定。
- 脚本用 `vp test`、`vp lint`、`vp fmt`、`vp build`、`vp dev`。`vp check` 一次跑格式、lint 和类型检查。
- lint 和格式配置写在 `vite.config.ts` 的 `lint` 块和 `fmt` 块。`packages/ui` 和 Web 产品共用 `scripts/web/web-vite.ts` 的预设，各自只加忽略路径和额外规则。
- 根目录只检查不属于任何自检项目的文件。各处都不格式化 Markdown，因为 oxfmt 按字符数对齐表格，中文表格会排歪。
- `vite` 依赖和根 `overrides` 用 `npm:` 别名指向 `vite-plus` 的 core（`@voidzero-dev/vite-plus-core`）。别名的版本取根 `bun.lock` 里该 `vite-plus` 声明的 core 版本。core 的版本号编码内置的 Vite 版本，不等于 `vite-plus` 的版本。`vp` 发现不一致就拒绝构建。
- server 和 bot 不用 Vite+。它们的测试用 `@cloudflare/vitest-pool-workers` 在 workerd 里跑，提供 D1、R2 绑定和每个测试独立的存储。这个包只支持 Vitest 4，而 Vite+ 自带 Vitest 5。server 的测试在 Vitest 5 下报未处理错误。
- 所以 server 和 bot 直接用 oxlint、oxfmt 和 Vitest 4，配置在各自的 `.oxfmtrc.json` 和 `.oxlintrc.json`，两份相同。等这个包支持 Vitest 5 后再迁移。

## 代价

- oxlint、oxfmt、类型检查后端（`tsrs`）和 Vitest 的版本由 `vite-plus` 决定，不能在项目里单独升。升 TypeScript 主版本时，要换成支持它的 `vite-plus`。
- Dependabot 不改 `npm:` 别名，所以只有根目录的 Dependabot 跟踪 `vite-plus`。它开 PR 后，`.github/workflows/vite-plus-sync.yml` 把版本写进各项目和别名，用 deploy key（secret `VITE_PLUS_SYNC_SSH_KEY`）推回 PR 分支，因为 `GITHUB_TOKEN` 的推送不会触发检查。`scripts/workspace/vite-plus.test.ts` 拦住任何不一致。手动升级时改根目录版本，再运行 `just vite-plus-sync`。
- 格式选项在三处：`scripts/web/web-vite.ts` 的 `webFmt`、根 `vite.config.ts` 的 `fmt` 块，以及 server 和 bot 的 `.oxfmtrc.json`。`scripts/workspace/workspace-topology.test.ts` 检查三处的格式选项是否一致。
