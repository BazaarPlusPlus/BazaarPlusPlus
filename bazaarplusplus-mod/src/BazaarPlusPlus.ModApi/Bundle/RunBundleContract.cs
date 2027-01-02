#nullable enable
namespace BazaarPlusPlus.ModApi.Bundle;

public enum RunBundleOpenFailureKind
{
    ContainerInvalid,
    PayloadInvalid,
    RunIdentityMismatch,
}

public sealed class RunBundleOpenResult
{
    private RunBundleOpenResult(
        OpenedRunBundle? value,
        RunBundleOpenFailureKind? failureKind,
        string? reason,
        Exception? exception
    )
    {
        Value = value;
        FailureKind = failureKind;
        Reason = reason;
        Exception = exception;
    }

    public OpenedRunBundle? Value { get; }

    public RunBundleOpenFailureKind? FailureKind { get; }

    public string? Reason { get; }

    public Exception? Exception { get; }

    public bool Succeeded => Value != null;

    internal static RunBundleOpenResult Success(OpenedRunBundle value) =>
        new(value, null, null, null);

    internal static RunBundleOpenResult Failure(
        RunBundleOpenFailureKind failureKind,
        string reason,
        Exception? exception = null
    ) => new(null, failureKind, reason, exception);
}

public sealed class OpenedRunBundle
{
    internal OpenedRunBundle(OpenedBundle bundle, RunPayload payload)
    {
        Bundle = bundle;
        Payload = payload;
    }

    public OpenedBundle Bundle { get; }

    public RunPayload Payload { get; }

    public bool TryGetReplayableBattle(string battleId, out RunBattle? battle)
    {
        battle = null;
        if (string.IsNullOrWhiteSpace(battleId))
            return false;
        if (
            Payload.ReplayableBattleIds == null
            || Payload.Battles == null
            || !Payload.ReplayableBattleIds.Contains(battleId, StringComparer.Ordinal)
        )
            return false;

        RunBattle? matched = null;
        foreach (var candidate in Payload.Battles)
        {
            if (!string.Equals(candidate.BattleId, battleId, StringComparison.Ordinal))
                continue;
            if (matched != null)
                return false;
            matched = candidate;
        }

        if (matched == null || !RunBundleContract.IsReplayable(matched))
            return false;
        battle = matched;
        return true;
    }
}

public static class RunBundleContract
{
    private static readonly string[] RequiredCardSetLabels =
    {
        "player_hand",
        "player_skills",
        "opponent_hand",
        "opponent_skills",
    };

    // MessagePack can overwrite a non-nullable collection's initializer with nil from the wire.
    public static bool IsReplayable(RunBattle? battle)
    {
        if (
            battle?.Replay
                is not {
                    SpawnMessageBytes.Length: > 0,
                    CombatMessageBytes.Length: > 0,
                    DespawnMessageBytes.Length: > 0,
                }
            || battle.Snapshots?.CardSets == null
            || battle.Snapshots.CardSets.Count != RequiredCardSetLabels.Length
        )
            return false;

        foreach (var label in RequiredCardSetLabels)
        {
            BattleCardSet? matched = null;
            foreach (var cardSet in battle.Snapshots.CardSets)
            {
                if (!string.Equals(cardSet.Label, label, StringComparison.Ordinal))
                    continue;
                if (matched != null)
                    return false;
                matched = cardSet;
            }

            if (
                matched == null
                || string.Equals(matched.Status, "Missing", StringComparison.OrdinalIgnoreCase)
            )
                return false;
        }

        return true;
    }

    public static RunBundleOpenResult Open(ReadOnlyMemory<byte> bundleBytes)
    {
        OpenedBundle bundle;
        try
        {
            bundle = BundleCodec.Open(bundleBytes);
        }
        catch (BundleException ex)
        {
            return RunBundleOpenResult.Failure(
                RunBundleOpenFailureKind.ContainerInvalid,
                ex.Reason,
                ex
            );
        }

        if (!RunPayloadCodec.TryDecode(bundle.RunPayload, out var payload, out var decodeReason))
        {
            return RunBundleOpenResult.Failure(
                RunBundleOpenFailureKind.PayloadInvalid,
                decodeReason ?? "run_payload_invalid"
            );
        }

        if (
            payload == null
            || !string.Equals(payload.RunId, bundle.Manifest.Run.RunId, StringComparison.Ordinal)
            || !string.Equals(
                payload.PlayerAccountId,
                bundle.Manifest.Run.PlayerAccountId,
                StringComparison.Ordinal
            )
        )
        {
            return RunBundleOpenResult.Failure(
                RunBundleOpenFailureKind.RunIdentityMismatch,
                "run_identity_mismatch"
            );
        }

        return RunBundleOpenResult.Success(new OpenedRunBundle(bundle, payload));
    }
}
