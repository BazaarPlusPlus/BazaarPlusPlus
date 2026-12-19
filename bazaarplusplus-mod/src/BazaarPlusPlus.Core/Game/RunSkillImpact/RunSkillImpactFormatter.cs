using BazaarPlusPlus.Localization;
using Kind = BazaarPlusPlus.Game.RunSkillImpact.RunSkillImpactKind;

namespace BazaarPlusPlus.Game.RunSkillImpact;

public static class RunSkillImpactFormatter
{
    public static string? Format(
        RunSkillImpactRecord? record,
        string languageCode,
        BppChineseLocaleMode chineseMode,
        Func<Guid, string?>? localizeCardTitle = null
    )
    {
        if (record == null || !record.HasImpact)
            return null;
        string Text(string en, string cn, string tw) =>
            new LocalizedTextSet(en, cn, tw).Resolve(languageCode, chineseMode);
        var parts = new List<string>();
        foreach (
            var group in record
                .Entries.Where(e => e.Kind == Kind.PermanentAttribute)
                .GroupBy(e => e.Attribute)
        )
        {
            var name = group.Key switch
            {
                "HealthMax" => Text("Max Health", "最大生命值", "最大生命值"),
                "Gold" => Text("Gold", "金币", "金幣"),
                "Income" => Text("Income", "收入", "收入"),
                "Experience" => Text("Experience", "经验值", "經驗值"),
                "Prestige" => Text("Prestige", "声望", "聲望"),
                _ => group.Key,
            };
            var count = group.Count();
            parts.Add(
                $"+{group.Sum(e => e.Amount)} {name}"
                    + (count > 1 ? Text($" ({count}x)", $"（{count} 次）", $"（{count} 次）") : "")
            );
        }

        var buckets = new List<string>();
        foreach (
            var group in record
                .Entries.Where(e => e.Kind == Kind.Spawn)
                .GroupBy(e => (e.Category, e.TemplateId))
        )
        {
            var n = group.Sum(e => e.Amount);
            string Label(string singular, string cn, string tw) =>
                Text(singular + (n > 1 ? "s" : ""), cn, tw);
            var title = group.Key.TemplateId is Guid id
                ? localizeCardTitle?.Invoke(id) ?? group.First().EnglishTitle
                : null;
            var name =
                title
                ?? group.Key.Category switch
                {
                    RunSkillSpawnCategory.Loot => Text("Loot", "战利品", "戰利品"),
                    RunSkillSpawnCategory.Potion => Label("Potion", "药水", "藥水"),
                    RunSkillSpawnCategory.Package => Label("Package", "包裹", "包裹"),
                    RunSkillSpawnCategory.RageItem => Label("Rage item", "狂怒物品", "狂怒物品"),
                    RunSkillSpawnCategory.SmallItem => Label("Small item", "小型物品", "小型物品"),
                    _ => Label("item", "物品", "物品"),
                };
            buckets.Add(Text($"{n} {name}", $"{n} 个{name}", $"{n} 個{name}"));
        }
        if (buckets.Count != 0)
            parts.Add(
                Text("Spawned ", "生成 ", "生成 ") + string.Join(Text(", ", "、", "、"), buckets)
            );
        var upgrades = record.UpgradedCount;
        if (upgrades > 0)
            parts.Add(
                Text(
                    $"Upgraded {upgrades} time{(upgrades > 1 ? "s" : "")}",
                    $"升级 {upgrades} 次",
                    $"升級 {upgrades} 次"
                )
            );
        foreach (
            var group in record
                .Entries.Where(e => e.Kind >= Kind.Income)
                .GroupBy(e => e.Kind)
                .OrderBy(g => g.Key)
        )
        {
            var n = group.Sum(e => e.Amount);
            var c = group.Count();
            parts.Add(
                group.Key switch
                {
                    Kind.Income when c == 1 => Text($"+{n} Gold", $"+{n} 金币", $"+{n} 金幣"),
                    Kind.Income => Text(
                        $"+{n} Gold ({c} days)",
                        $"+{n} 金币（{c} 天）",
                        $"+{n} 金幣（{c} 天）"
                    ),
                    Kind.Sell => Text(
                        $"+{n} sell Gold ({c} sold)",
                        $"卖出 +{n} 金币（{c} 件）",
                        $"賣出 +{n} 金幣（{c} 件）"
                    ),
                    Kind.Reroll => Text(
                        $"Saved {n} Gold ({c} reroll{(c > 1 ? "s" : "")})",
                        $"刷新省下 {n} 金币（{c} 次）",
                        $"刷新省下 {n} 金幣（{c} 次）"
                    ),
                    _ => Text(
                        $"Saved {n} Gold ({c} bought)",
                        $"省下 {n} 金币（{c} 件）",
                        $"省下 {n} 金幣（{c} 件）"
                    ),
                }
            );
        }
        return Text("This run: ", "本局累计：", "本局累計：") + string.Join(" · ", parts);
    }
}
