using Modify = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAbilityActionSpec.PermanentPlayerAttributeModify;

namespace BazaarPlusPlus.Game.RunSkillImpact;

public sealed partial class RunSkillImpactTracker
{
    private sealed record Writer(string Source, string Effect, string Attribute, int? Amount);

    private void Permanent(
        IReadOnlyList<RunSkillEffectExecutedEvent> effects,
        IReadOnlyList<RunSkillEffectAuraExecutedEvent> auras,
        Dictionary<string, int> changes,
        bool combat,
        bool spentGold = false
    )
    {
        var writers = new List<Writer>();
        var polluted = new HashSet<string>();
        if (
            changes.GetValueOrDefault("Level") > 0
            || auras.Any(a =>
                (a.AttributeType == null || a.AttributeType == "HealthMax")
                && (
                    a.AppliedTo.Contains(RunSkillEffectTarget.Player)
                    || a.RemovedFrom.Contains(RunSkillEffectTarget.Player)
                )
                && !IsEconomyAura(a)
            )
        )
            polluted.Add("HealthMax");
        foreach (var e in effects.Where(e => e.TargetIsPlayer))
        {
            var actions = Ability(e.SourceInstanceId, e.EffectId, combat)
                ?.Actions.OfType<Modify>()
                .Where(m =>
                    m.TargetsPlayer
                    && (e.AttributeType == null || m.AttributeType == e.AttributeType)
                )
                .ToArray();
            if (actions == null || actions.Length == 0)
            {
                if (e.AttributeType != null)
                    polluted.Add(e.AttributeType);
                else if (
                    e.ActionType.Contains(
                        "PlayerModifyAttribute",
                        StringComparison.OrdinalIgnoreCase
                    )
                    || e.ActionType.Contains(
                        "PlayerAttributeModify",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                    polluted.Add("*");
                continue;
            }
            foreach (var m in actions)
            {
                var id = e.SourceInstanceId!;
                if (m.Operation != RunSkillAttributeOp.Add)
                {
                    polluted.Add(m.AttributeType);
                    continue;
                }
                if (m.Value is RunSkillValueSpec.AttributeChange)
                    writers.Add(new(id, e.EffectId, m.AttributeType, null));
                else if (Value(Cards[id], m.Value) is double amount)
                    writers.Add(new(id, e.EffectId, m.AttributeType, (int)amount));
                else
                {
                    polluted.Add(m.AttributeType);
                    Reject(RunSkillImpactIssue.MissingValue, [id], null, m.AttributeType);
                }
            }
        }

        foreach (var group in writers.GroupBy(w => w.Attribute))
        {
            var attr = group.Key;
            var fixedWriters = group.Where(w => w.Amount > 0).ToArray();
            var delta = group
                .Where(w => !w.Amount.HasValue)
                .GroupBy(w => w.Source)
                .Select(g => g.First())
                .ToArray();
            var expected = fixedWriters.Sum(w => w.Amount!.Value);
            // A gold purchase can hide a simultaneous fixed gain in the net change.
            var measured =
                changes.TryGetValue(attr, out var diff) && !(spentGold && attr == "Gold");
            if (measured && diff < expected && diff >= 0 && fixedWriters.Length > 1)
            {
                Reject(
                    RunSkillImpactIssue.AttributeAmbiguous,
                    group.Select(w => w.Source),
                    diff,
                    attr
                );
                continue;
            }
            foreach (var w in fixedWriters)
            {
                var amount = w.Amount!.Value;
                if (measured && diff >= 0)
                    amount = Math.Min(diff, amount);
                Credit(
                    new(
                        RunSkillImpactKind.PermanentAttribute,
                        amount,
                        w.Source,
                        w.Effect,
                        _message,
                        attr
                    )
                );
            }
            if (delta.Length == 0)
                continue;
            // The change is already included in the server delta. Multiple executions of one
            // skill in a frame share one residual, never a second evaluation of its modifier.
            var remaining = diff - expected;
            if (
                !measured
                || delta.Length != 1
                || polluted.Contains(attr)
                || polluted.Contains("*")
                || remaining <= 0
            )
            {
                Reject(
                    polluted.Contains(attr) || polluted.Contains("*")
                        ? RunSkillImpactIssue.AttributePolluted
                        : RunSkillImpactIssue.AttributeAmbiguous,
                    delta.Select(w => w.Source),
                    measured ? remaining : null,
                    attr
                );
                continue;
            }
            Credit(
                new(
                    RunSkillImpactKind.PermanentAttribute,
                    remaining,
                    delta[0].Source,
                    delta[0].Effect,
                    _message,
                    attr
                )
            );
        }
    }

    private bool IsEconomyAura(RunSkillEffectAuraExecutedEvent e) =>
        e.SourceInstanceId != null
        && Cards.TryGetValue(e.SourceInstanceId, out var c)
        && Skill(c)
            ?.GetActiveAuras(c.Tier)
            .Any(a =>
                a.Id == e.EffectId
                && a.Action
                    is RunSkillAuraActionSpec.IncomeAura
                        or RunSkillAuraActionSpec.RerollCostAura
            ) == true;

    private void Upgrades(
        IEnumerable<RunSkillEffectExecutedEvent> effects,
        IReadOnlyList<RunSkillCardUpgradedEvent> upgrades
    )
    {
        var candidates = effects
            .Where(e =>
                Ability(e.SourceInstanceId, e.EffectId)
                    ?.Actions.Any(a => a is RunSkillAbilityActionSpec.CardUpgrade) == true
            )
            .ToList();
        foreach (
            var upgrade in upgrades.OrderByDescending(u =>
                candidates.Any(e => e.TargetCardInstanceId == u.InstanceId)
            )
        )
        {
            var matches = candidates
                .Where(e => e.TargetCardInstanceId == upgrade.InstanceId)
                .ToArray();
            if (matches.Length == 0)
                matches = candidates.Where(e => e.TargetCardInstanceId == null).ToArray();
            if (matches.Length == 0)
                continue;
            if (matches.Select(e => e.SourceInstanceId).Distinct().Count() != 1)
            {
                Reject(
                    RunSkillImpactIssue.UpgradeAmbiguous,
                    matches.Select(e => e.SourceInstanceId!),
                    1
                );
                continue;
            }
            var match = matches[0];
            candidates.Remove(match);
            Credit(
                new(
                    RunSkillImpactKind.Upgrade,
                    1,
                    match.SourceInstanceId!,
                    match.EffectId,
                    _message,
                    TargetId: upgrade.InstanceId
                )
            );
        }
    }
}
