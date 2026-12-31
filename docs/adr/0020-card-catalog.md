# Card Catalog 由 BPP 从游戏导出并公开发布

QQ 机器人的战绩图、网站的对局详情和图鉴、安装器的本地历史，都要按 TemplateId 显示卡图、卡名、卡牌文字、遭遇和附魔效果。玩家认卡靠卡面。Bundle 的结算截图只覆盖约 34% 的 Bundle，而且只有最后一局。对局记录只在部分事件里存实例数值，所以查一张卡在各品质下的基础效果，需要一份带版本的游戏定义。游戏更新会加卡、改卡面和文字，这份数据要跟着游戏自动更新。安装器的历史还要断网可用。

## 决定

### 来源和内容

- BPP 自己从游戏导出 Card Catalog，在公开桶里维护一套。
- 资源来自 Steam `online` 分支 Windows depot 的 Addressables（`StreamingAssets/aa`）。各桌面 depot 的美术相同。`bazaarplusplus-mod/tools/SteamSnapshot` 的 `card-art` 命令只下载 Addressables 目录和要用的资源包。
- TemplateId 到 ArtKey 的对应和英文定义来自游戏自己下载的 [GameData](https://data.playthebazaar.com/bazaar/static/GameData.db.zip)。depot 里的 GameData 比它旧几个月，缺几百个物品。
- 中文来自游戏的 [zh-CN 翻译库](https://data.playthebazaar.com/bazaar/static/translations/zh-CN.bytes)。
- 解析按游戏自己的方式：ArtKey 经 Addressables 目录得到资源路径。
- 导出四类内容：
  - Card Art：物品、技能和遭遇的卡图，英雄头像和徽章，游戏原生图标。
  - Card Text：每种语言一份，含物品和技能的定义、附魔和关键词说明。
  - Encounter Catalog：每种语言一份，含怪物阵容和奖励、商人与训练师的刷牌规则、事件选项和祭坛行为。读者只在需要时加载它。
  - Enchantment FX：物品材质描述、每张卡的附魔遮罩和共享特效纹理。原始资源包、粒子预制件和着色器程序不发布。遮罩和纹理用无损 WebP，并保留透明像素的 RGB，因为着色器按通道读它们。
- `index.json` 的结构、文件名规则和各载荷的版本由 [`contract.json`](../../packages/ui/src/catalog/contract.json) 定义。
- Card Text 只记录静态定义。能从定义求出的数值才给出，求不出的行要标出来。展示端对这样的行提示不可用，不能拿零、其他品质的值或占位符编号填空。历史对局的实例数值读对局记录。

### 发布

- 写入公开桶 `bazaarplusplus-public` 的 `card-art/` 前缀，由 `release/snapshots/card-art.ts` 执行。
- `index.json` 以外的文件按内容摘要命名，只增不删。`index.json` 最后写入，所以读者读到的 index 引用的文件都已存在。
- 游戏移除的 TemplateId 保留上一版 index 的条目。游戏更新前的对局因此仍有卡图、文字和附魔效果。
- `.github/workflows/card-art.yml` 定时比较 Steam buildid、GameData 和翻译库的 ETag 与已发布的 index。有变化才下载、导出和发布。失败只影响这个工作流，下次运行重试。
- 发布有覆盖率门禁，不达标就不发布：
  - 导出器在发布模式下按比例检查物品、技能和遭遇，并检查英雄和图标的数量。`--require-fx` 还要求附魔材质。门槛是 `bazaarplusplus-installer/src-tauri/card-catalog/src/extract.rs` 的 `MIN_*` 常量。
  - 上传前，`release/snapshots/card-art.ts` 的 `checkArtCoverage` 要求图鉴可见的每张卡和遭遇都有卡图。

### 一份 Rust 导出器

- 导出器是 Rust crate `card-catalog`，位于 `bazaarplusplus-installer/src-tauri/card-catalog/`，是安装器 Cargo workspace 的成员。发布工作流经 `just installer::card-art` 运行它。安装器用它导出本机安装的游戏。
- 它自己读 Unity 资源。UnityFS 资源包和 SerializedFile 按资源包内嵌的类型树解析，只支持 SerializedFile 格式 22 及以后。纹理用 `texture2ddecoder` 解码。Addressables 目录的解析也是自己写的。
- 输出逐字节稳定，已发布的文件名才不变。这些规则继承自原来的 Python 导出器：
  - 缩放照搬 Pillow 12 `libImaging/Resample.c` 的定点实现。
  - WebP 用 libwebp 1.6.0 和 Pillow 12 相同的参数编码，并经过 WebPMux。
  - JSON 按 Python `json.dumps(sort_keys=True, ensure_ascii=False, separators=(",", ":"))` 写出。浮点数按 Python `repr` 输出，取整按 Python `round`（.5 取偶数）。

### 安装器本地导出

- 安装器不联网取素材，从本机安装的游戏导出。
- 导出在子进程里运行（`bppinstaller card-catalog`）。导出峰值超过 1 GB 内存，发布配置是 `panic = "abort"`。放在子进程里，出错不会带走安装器。
- 子进程在 stdin 关闭时退出。它不会比安装器活得久，也不会挡住安装器更新。
- 子进程以低优先级运行（Windows 为 BELOW_NORMAL，其他平台 nice 10），最多用一半 CPU 核心，上限 4 个。
- 子进程先把输入放到临时目录。它单独复制 `zh-CN.bytes`，用 SQLite 在线备份取得 `GameData.db` 的一致快照，包含已提交到 WAL 的事务。备份库切回 `journal_mode=DELETE`，导出时只需读一个数据库文件。
- 直接备份或校验失败时，子进程尝试从同目录的 `GameData.db.zip` 提取数据库，解压上限为 512 MiB，之后再校验必需的表。
- 一直导出到同一个目录（`<缓存目录>/BazaarPlusPlusInstaller/card-catalog/`），并把上一次的 `index.json` 当作上一版。游戏删掉的卡仍有卡图和卡名，导出期间旧目录仍可用。`index.json` 原子替换，旧的语言文件删除。旧 `index.json` 损坏时跳过旧索引。
- 本地导出在替换 `index.json` 后原子写入私有的 `.art-cache.json`。导出格式和 `catalog.hash` 未变时，数据或翻译热更新只重建文本、遭遇和索引，复用已核对文件的美术资源及已确认无素材的键。新增或缺失的素材按需补提。手动「重新生成」会跳过缓存读取并全量刷新。发布流程不读写该文件。
- 安装器保留子进程 stderr 末尾最多 40 行、8 KiB。导出失败时将诊断写入 `last-error.log`，并通过 `CardCatalogStatus.lastError` 向界面提供简短摘要。
- `revision` 取自导出格式版本、`StreamingAssets/aa/catalog.hash`、GameData 和 zh-CN 翻译的 ETag。`revision` 变了才重新导出。导出失败的 `revision` 只在手动重新生成时重试。
- 页面经自定义协议 `bppcard://` 读取文件。协议只提供 `index.json` 和内容摘要文件名。

### 公开分发和 CDN

- 公开桶放游戏的美术、文本和材质，是本记录自己的决定。[ADR 0007](0007-one-public-bucket-and-domain.md) 不让游戏本体文件进公开桶。[ADR 0012](0012-android-app.md) 的合作授权只覆盖 interop。
- 浏览器直接读 `cdn.bazaarplusplus.com/card-art/`。域名上有两条只作用于 `/card-art/` 的 Cloudflare 规则，它们不在仓库里：
  - Cache Rule：全部文件进边缘缓存。`index.json` 的边缘和浏览器 TTL 是 1 小时，其余文件是一年。没有这条规则时，JSON 每次请求都回源 R2。
  - Response Header Transform Rule：无条件加 `Access-Control-Allow-Origin: *`。同一个文件既被 `<img>` 读（不带 `Origin`），也被 `fetch` 读（带 `Origin`）。边缘缓存不按 `Origin` 区分，所以这个头不能取决于请求。

## 否决的方案

- 只用 Bundle 截图：覆盖 34%，只有最后一局。
- 在游戏里用 mod 导出：要运行客户端，不能无人值守。渲染结果还随棋盘和玩家状态变化，不能当静态定义。
- 引用第三方站点或 BazaarDB API：每次查阅都依赖外部服务的地址和可用性，历史版本的保留也不由我们控制。
- 挂在 `steam-snapshot-channel.yml` 后面运行：提取失败时每小时重下约 1.5 GB，还会让快照工作流变红，掩盖登录失效等问题。
- 每个物品、每种附魔烘焙一张图：按 1,428 个物品、16 种附魔估算，一套约 536 MiB，动画还要更多帧。
- 只用 CSS 颜色和边框提示附魔：表达不了材质驱动的纹理位移和局部明暗。
- Python 导出器：曾经由 `bazaarplusplus-bot/tools/card-art/` 的脚本（UnityPy、Pillow）导出，只在发布工作流里运行。安装器也要导出时放弃了它：
  - 随安装器附带 Python 或打包后的导出程序，多一份运行时和一份代码，安装包大 30–40 MB。
  - 用 PyO3 嵌入，仍要带 Python 运行时和原生扩展。导出时的崩溃和 3–4 GB 内存会直接影响安装器。
  - 切换前，Python 和 Rust 的输出在同一 Steam build 上逐文件一致。
- 安装器从 CDN 下载素材：断网就没有卡图。
- 在安装器主进程里导出：panic 会让安装器退出，内存峰值也留在安装器进程里。
- 每次导出用一个新的空目录：游戏删掉的卡会失去卡图，导出期间也没有可用的目录。
- 网站经 Worker 同源转发 `/card-art/`：曾经这样做，每个文件都算一次 Worker 调用。现在浏览器直接读 CDN，跨域头由上面的 Transform Rule 负责。
- 把小文件合并成容器文件（多个文件首尾相接，index 记录每个成员的位置）：
  - 一张附魔卡只读 1 到 5 张特效贴图。合并后每个页面都要读全部约 590 KB，第一个特效也要等整个文件。
  - 英雄图单独请求已经划算。
  - 图标合并只改善首次访问。代价是只在当前页面有效的 `blob:` 地址，index 也多一个写入方。
  - Cache Rule 已经让 R2 读取次数与访问量无关，合并不再省钱。

## 代价

- Unity 资源格式由我们自己维护。游戏升级 Unity 后，SerializedFile、类型树或 Addressables 目录的格式一变，覆盖率门禁就会让发布失败，需要改读取器。
- 字节稳定依赖 libwebp 的版本和 Pillow 的算法。升级 `libwebp-sys` 可能改变所有 WebP 的文件名，届时要重新发布全部文件。
- 只支持实际用到的纹理格式和普通 Sprite（加上未旋转的 SpriteAtlas）。遇到其他格式时，跳过这张卡并报告。
- 读者要下载所选语言的整份 Card Text。随玩家、棋盘或临时效果变化的数值，静态定义给不出。
- 安装器第一次导出完成前，或者找不到游戏和游戏缓存时，卡牌只有战斗快照里的名字，没有卡图、文字和附魔效果。
