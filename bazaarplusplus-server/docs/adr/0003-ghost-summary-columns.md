# ADR 0003：Ghost 摘要使用普通列

状态：已接受
日期：2026-09-12（2026-11-14 加入本地玩家进度，2026-11-20 加入对象键副本）

## 决策

D1 的 Ghost 表 `ghost_battle_summaries` 用普通列保存摘要，加一列父 Bundle 对象键副本，不存投影 JSON。可空的英雄、段位、评分和本地玩家进度保持 SQL NULL，响应输出 JSON null。

HTTP 仍按上传者视角构造 `player` 和 `opponent` 对象；`player` 是挑战者，`opponent` 是被查询的本地玩家。普通列名不是公开的扁平 API。

上传 manifest 的校验、描述符和完整 R2 Bundle/Run 不变。D1 摘要及发现响应只省去 Mod 不消费的属性，省去的字段列在 [`GET /ghost-battles`](../api-reference.md#get-ghost-battles)。挑战者段位和评分保留：Mod 在 `bazaarplusplus-mod/src/BazaarPlusPlus.ModApi/Clients/GhostBattleClient.cs` 的 `TryParseBattle` 中读取它们，并在 History 的 Ghost 战斗行中显示。

## 本地玩家进度

`opponent_level`、`opponent_prestige`、`opponent_victories` 是挑战者遇到的本地玩家进度。Mod 用它们判断一场 Ghost 对局打的是自己哪一局 Run：游戏和 Bundle 都不记录对手快照来自哪一局，只能比对推断。对生产数据抽样（12 个本地账号、70 场 Ghost 对局）：

- 只用英雄、天数和时间先后，候选 Run 的中位数为 8–10 个，不能区分。
- 加上三项进度，第 5 天起 43 场中 34 场只剩一个候选，其余最多 3 个；第 1–4 天 20 场中只有 1 场唯一。
- 下载后再比对物品和技能，有源 Run 的 63 场都唯一命中。

三列取自已校验的 manifest，值可为 null。

## 对象键副本

提交批次写入 Ghost 行时，复制父 Bundle 的 `object_key`。发现查询因此只读 Ghost 表，每返回一行读一行；每行 JOIN `bundles` 时它是最慢的高频语句，占 D1 总耗时约 24%。

这一列不出现在响应里，只用来在查询时签下载 URL。它和父 Bundle 在同一批次写入，不会单独变化；父 Bundle 删除时 Ghost 行随外键级联删除，所以不会指向已删除的对象。

## 不变的业务语义

- 主键为 `(uploader_account_id, battle_id)`，冲突时 `DO NOTHING`，不合并、不回填首次投影。
- 资格过滤只接受自身对手或已经记录的上传者。`bundle_uploaders` 是 Bundle 批次的最后一条提交语句，不成为认证事实。
- Ghost 查询五天；行随父 Bundle 保留十五天（[ADR 0002](0002-d1-retention.md)）。

## 替代方案

未采用五天删整行：会缩短十五天内首次投影保护。
