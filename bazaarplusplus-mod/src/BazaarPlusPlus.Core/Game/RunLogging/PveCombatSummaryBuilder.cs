#nullable enable
using BazaarPlusPlus.Core.Events;

namespace BazaarPlusPlus.Game.RunLogging;

// Shared host-independent accumulator for lightweight PvE combat summaries (ADR-0012, ADR-0028).
// Desktop and Android stream adapters feed primitive observations from CombatSim into this builder
// so both hosts emit identical pve_combat_recorded facts without duplicating aggregation rules.
public sealed class PveCombatSummaryBuilder
{
    // CombatSim frames run at 50 ms per frame, so frame index 600 marks t = 30.0 s (Sandstorm).
    public const int Post30sFrameIndex = 600;

    private readonly string? _encounterId;
    private readonly int? _day;
    private readonly int? _hour;
    private readonly string? _winner;
    private readonly string? _loser;
    private readonly int _frameCount;

    private List<float>? _goldThresholds;
    private List<float>? _xpThresholds;
    private int _goldThresholdsHit;
    private int _xpThresholdsHit;
    private Dictionary<string, Dictionary<string, int>>? _cardStats;

    private readonly HealthExtremes _playerHealth = new();
    private readonly HealthExtremes _opponentHealth = new();

    private bool _reached30s;
    private long _playerDamageTakenAfter30s;
    private long _opponentDamageTakenAfter30s;

    private Dictionary<string, int>? _playerAttributeChanges;
    private Dictionary<QuestKey, QuestState>? _cardQuestChanges;
    private Dictionary<string, Dictionary<string, int>>? _cardAttributeChanges;

    public PveCombatSummaryBuilder(
        string? encounterId,
        int? day,
        int? hour,
        string? winner,
        string? loser,
        int frameCount
    )
    {
        _encounterId = encounterId;
        _day = day;
        _hour = hour;
        _winner = winner;
        _loser = loser;
        _frameCount = frameCount < 0 ? 0 : frameCount;
        _reached30s = _frameCount > Post30sFrameIndex;
    }

    public void AddGoldThreshold(float threshold)
    {
        _goldThresholds ??= new List<float>();
        _goldThresholds.Add(threshold);
    }

    public void AddXpThreshold(float threshold)
    {
        _xpThresholds ??= new List<float>();
        _xpThresholds.Add(threshold);
    }

    public void RecordMonsterGoldReceived() => _goldThresholdsHit++;

    public void RecordMonsterXpReceived() => _xpThresholdsHit++;

    public void SetCardStat(string? instanceId, string? statName, int value)
    {
        if (string.IsNullOrEmpty(instanceId) || string.IsNullOrEmpty(statName))
            return;

        _cardStats ??= new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        if (!_cardStats.TryGetValue(instanceId!, out var perCard))
        {
            perCard = new Dictionary<string, int>(StringComparer.Ordinal);
            _cardStats[instanceId!] = perCard;
        }
        perCard[statName!] = value;
    }

    public void RecordPlayerAttributeUpdate(
        int frameIndex,
        bool isPlayer,
        string? attributeName,
        int previousValue,
        int currentValue
    )
    {
        if (string.IsNullOrEmpty(attributeName))
            return;

        if (string.Equals(attributeName, "Health", StringComparison.Ordinal))
        {
            if (isPlayer)
                _playerHealth.RecordHealthUpdate(frameIndex, previousValue, currentValue);
            else
                _opponentHealth.RecordHealthUpdate(frameIndex, previousValue, currentValue);
            return;
        }

        if (!isPlayer || !IsPersistentPlayerAttribute(attributeName!))
            return;

        _playerAttributeChanges ??= new Dictionary<string, int>(StringComparer.Ordinal);
        _playerAttributeChanges[attributeName!] = currentValue;
    }

    // Tracks intra-frame Health adjustments for health_min reconciliation, and counts incoming
    // damage (Damage, Burn, Poison, Sandstorm) hitting Health or Shield on frames >= 600 (30 s).
    public void RecordHealthAdjustment(
        int frameIndex,
        bool isPlayer,
        string? damageType,
        string? attributeChanged,
        int amount
    )
    {
        if (string.Equals(attributeChanged, "Health", StringComparison.Ordinal))
        {
            if (isPlayer)
                _playerHealth.RecordHealthAdjustment(frameIndex, amount);
            else
                _opponentHealth.RecordHealthAdjustment(frameIndex, amount);
        }

        if (frameIndex < Post30sFrameIndex)
            return;

        _reached30s = true;
        if (
            amount >= 0
            || attributeChanged is not ("Health" or "Shield")
            || damageType is not ("Damage" or "Burn" or "Poison" or "Sandstorm")
        )
        {
            return;
        }

        var loss = -(long)amount;
        if (isPlayer)
            _playerDamageTakenAfter30s += loss;
        else
            _opponentDamageTakenAfter30s += loss;
    }

    public void RecordCardQuestUpdated(
        string? instanceId,
        int questGroupIndex,
        int questEntryIndex,
        int newProgress
    )
    {
        if (string.IsNullOrEmpty(instanceId))
            return;

        _cardQuestChanges ??= new Dictionary<QuestKey, QuestState>();
        var key = new QuestKey(instanceId!, questGroupIndex, questEntryIndex);
        _cardQuestChanges.TryGetValue(key, out var existing);
        _cardQuestChanges[key] = new QuestState(newProgress, existing.Completed);
    }

    public void RecordCardQuestCompleted(
        string? instanceId,
        int questGroupIndex,
        int questEntryIndex
    )
    {
        if (string.IsNullOrEmpty(instanceId))
            return;

        _cardQuestChanges ??= new Dictionary<QuestKey, QuestState>();
        var key = new QuestKey(instanceId!, questGroupIndex, questEntryIndex);
        _cardQuestChanges.TryGetValue(key, out var existing);
        _cardQuestChanges[key] = new QuestState(existing.Progress, completed: true);
    }

    public void RecordCardAttributeUpdate(
        string? instanceId,
        string? attributeName,
        int currentValue
    )
    {
        if (
            string.IsNullOrEmpty(instanceId)
            || string.IsNullOrEmpty(attributeName)
            || !IsPersistentCardAttribute(attributeName!)
        )
        {
            return;
        }

        _cardAttributeChanges ??= new Dictionary<string, Dictionary<string, int>>(
            StringComparer.Ordinal
        );
        if (!_cardAttributeChanges.TryGetValue(instanceId!, out var perCard))
        {
            perCard = new Dictionary<string, int>(StringComparer.Ordinal);
            _cardAttributeChanges[instanceId!] = perCard;
        }
        perCard[attributeName!] = currentValue;
    }

    public void RecordCardAttributeDeleted(string? instanceId, string? attributeName)
    {
        if (
            string.IsNullOrEmpty(instanceId)
            || string.IsNullOrEmpty(attributeName)
            || _cardAttributeChanges == null
        )
        {
            return;
        }

        if (_cardAttributeChanges.TryGetValue(instanceId!, out var perCard))
        {
            perCard.Remove(attributeName!);
            if (perCard.Count == 0)
                _cardAttributeChanges.Remove(instanceId!);
        }
    }

    public PveCombatSummary Build()
    {
        _playerHealth.Flush();
        _opponentHealth.Flush();

        return new PveCombatSummary
        {
            EncounterId = _encounterId,
            Day = _day,
            Hour = _hour,
            Winner = _winner,
            Loser = _loser,
            FrameCount = _frameCount,
            OpponentHealthThresholdsForGold = _goldThresholds is { Count: > 0 }
                ? new List<float>(_goldThresholds)
                : null,
            OpponentHealthThresholdsForXp = _xpThresholds is { Count: > 0 }
                ? new List<float>(_xpThresholds)
                : null,
            GoldThresholdsHit = _goldThresholdsHit,
            XpThresholdsHit = _xpThresholdsHit,
            CardStats = CopySortedNestedMap(_cardStats),
            PlayerHealthStart = _playerHealth.Start,
            PlayerHealthEnd = _playerHealth.End,
            PlayerHealthMin = _playerHealth.Min,
            OpponentHealthStart = _opponentHealth.Start,
            OpponentHealthEnd = _opponentHealth.End,
            OpponentHealthMin = _opponentHealth.Min,
            PlayerDamageTakenAfter30s = _reached30s
                ? SaturatingInt(_playerDamageTakenAfter30s)
                : null,
            OpponentDamageTakenAfter30s = _reached30s
                ? SaturatingInt(_opponentDamageTakenAfter30s)
                : null,
            PlayerAttributeChanges = CopySortedMap(_playerAttributeChanges),
            CardQuestChanges = BuildSortedQuestChanges(_cardQuestChanges),
            CardAttributeChanges = CopySortedNestedMap(_cardAttributeChanges),
        };
    }

    // Precompute from the host enum so new Custom_ and Quest_ members are retained.
    public static string? PlayerAttribute<T>(T value, bool player)
        where T : struct, Enum =>
        AttributeNames<T>.Player.TryGetValue(value, out var name) && (player || name == "Health")
            ? name
            : null;

    public static string? CardAttribute<T>(T value)
        where T : struct, Enum =>
        AttributeNames<T>.Card.TryGetValue(value, out var name) ? name : null;

    private static class AttributeNames<T>
        where T : struct, Enum
    {
        internal static readonly Dictionary<T, string> Player = new();
        internal static readonly Dictionary<T, string> Card = new();

        static AttributeNames()
        {
            foreach (T value in Enum.GetValues(typeof(T)))
            {
                var name = value.ToString();
                if (name == "Health" || IsPersistentPlayerAttribute(name))
                    Player[value] = name;
                if (IsPersistentCardAttribute(name))
                    Card[value] = name;
            }
        }
    }

    public static bool IsPersistentPlayerAttribute(string attributeName) =>
        attributeName
            is "Gold"
                or "Experience"
                or "Income"
                or "HealthMax"
                or "HealthRegen"
                or "Prestige"
                or "Level"
                or "RerollCostModifier"
        || attributeName.StartsWith("Custom_", StringComparison.Ordinal);

    public static bool IsPersistentCardAttribute(string attributeName) =>
        attributeName is "BuyPrice" or "SellPrice" or "Counter" or "QuestCompletedCount" or "Tiny"
        || attributeName.StartsWith("Custom_", StringComparison.Ordinal)
        || attributeName.StartsWith("Quest_", StringComparison.Ordinal);

    private static Dictionary<string, int>? CopySortedMap(Dictionary<string, int>? source)
    {
        if (source is not { Count: > 0 })
            return null;

        var copy = new Dictionary<string, int>(source.Count, StringComparer.Ordinal);
        foreach (var pair in source.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            copy[pair.Key] = pair.Value;
        return copy;
    }

    private static Dictionary<string, Dictionary<string, int>>? CopySortedNestedMap(
        Dictionary<string, Dictionary<string, int>>? source
    )
    {
        if (source is not { Count: > 0 })
            return null;

        var copy = new Dictionary<string, Dictionary<string, int>>(
            source.Count,
            StringComparer.Ordinal
        );
        foreach (var pair in source.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var nested = CopySortedMap(pair.Value);
            if (nested != null)
                copy[pair.Key] = nested;
        }
        return copy.Count > 0 ? copy : null;
    }

    private static List<PveCardQuestChange>? BuildSortedQuestChanges(
        Dictionary<QuestKey, QuestState>? source
    )
    {
        if (source is not { Count: > 0 })
            return null;

        var list = new List<PveCardQuestChange>(source.Count);
        foreach (
            var pair in source
                .OrderBy(entry => entry.Key.InstanceId, StringComparer.Ordinal)
                .ThenBy(entry => entry.Key.QuestGroupIndex)
                .ThenBy(entry => entry.Key.QuestEntryIndex)
        )
        {
            list.Add(
                new PveCardQuestChange
                {
                    InstanceId = pair.Key.InstanceId,
                    QuestGroupIndex = pair.Key.QuestGroupIndex,
                    QuestEntryIndex = pair.Key.QuestEntryIndex,
                    Progress = pair.Value.Progress,
                    Completed = pair.Value.Completed,
                }
            );
        }
        return list;
    }

    private static int SaturatingInt(long value) =>
        value >= int.MaxValue ? int.MaxValue
        : value <= 0 ? 0
        : (int)value;

    private sealed class HealthExtremes
    {
        private bool _hasValue;
        private int _start;
        private int _end;
        private int _min;

        private int _pendingFrameIndex = -1;
        private bool _hasPendingHealth;
        private int _pendingPrevious;
        private int _pendingCurrent;
        private readonly List<int> _pendingHealthAdjustments = new();

        public int? Start => _hasValue ? _start : null;
        public int? End => _hasValue ? _end : null;
        public int? Min => _hasValue ? _min : null;

        public void RecordHealthUpdate(int frameIndex, int previousValue, int currentValue)
        {
            AdvanceFrame(frameIndex);
            if (!_hasPendingHealth)
            {
                _pendingPrevious = previousValue;
                _pendingCurrent = currentValue;
                _hasPendingHealth = true;
                return;
            }

            _pendingCurrent = currentValue;
        }

        public void RecordHealthAdjustment(int frameIndex, int amount)
        {
            AdvanceFrame(frameIndex);
            _pendingHealthAdjustments.Add(amount);
        }

        public void Flush()
        {
            if (_hasPendingHealth)
            {
                var frameMin = Math.Min(_pendingPrevious, _pendingCurrent);
                if (
                    _pendingHealthAdjustments.Count > 0
                    && (
                        TryWalkAdjustments(clampZero: false, frameMin, out var walkMin)
                        || (
                            _pendingCurrent >= 0
                            && TryWalkAdjustments(clampZero: true, frameMin, out walkMin)
                        )
                    )
                )
                {
                    frameMin = walkMin;
                }

                if (!_hasValue)
                {
                    _start = _pendingPrevious;
                    _min = frameMin;
                    _end = _pendingCurrent;
                    _hasValue = true;
                }
                else
                {
                    _min = Math.Min(_min, frameMin);
                    _end = _pendingCurrent;
                }
            }

            _hasPendingHealth = false;
            _pendingHealthAdjustments.Clear();
            _pendingFrameIndex = -1;
        }

        private bool TryWalkAdjustments(bool clampZero, int initialMin, out int walkMin)
        {
            long cursor = _pendingPrevious;
            long min = initialMin;
            for (var i = 0; i < _pendingHealthAdjustments.Count; i++)
            {
                cursor += _pendingHealthAdjustments[i];
                if (clampZero && cursor < 0L)
                    cursor = 0L;
                if (cursor < min)
                    min = cursor;
            }

            if (cursor != _pendingCurrent)
            {
                walkMin = initialMin;
                return false;
            }

            walkMin =
                min < int.MinValue ? int.MinValue
                : min > int.MaxValue ? int.MaxValue
                : (int)min;
            return true;
        }

        private void AdvanceFrame(int frameIndex)
        {
            if (_pendingFrameIndex != frameIndex)
            {
                Flush();
                _pendingFrameIndex = frameIndex;
            }
        }
    }

    private readonly struct QuestKey : IEquatable<QuestKey>
    {
        public string InstanceId { get; }
        public int QuestGroupIndex { get; }
        public int QuestEntryIndex { get; }

        public QuestKey(string instanceId, int questGroupIndex, int questEntryIndex)
        {
            InstanceId = instanceId;
            QuestGroupIndex = questGroupIndex;
            QuestEntryIndex = questEntryIndex;
        }

        public bool Equals(QuestKey other) =>
            QuestGroupIndex == other.QuestGroupIndex
            && QuestEntryIndex == other.QuestEntryIndex
            && string.Equals(InstanceId, other.InstanceId, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is QuestKey other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(InstanceId),
                QuestGroupIndex,
                QuestEntryIndex
            );
    }

    private readonly struct QuestState
    {
        public int? Progress { get; }
        public bool Completed { get; }

        public QuestState(int? progress, bool completed)
        {
            Progress = progress;
            Completed = completed;
        }
    }
}
