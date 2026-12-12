#nullable enable
using System.Security.Cryptography;
using BazaarGameShared;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.ModApi.Bundle;
using MessagePack;

internal sealed record GameReplay(string BattleId, GameSim Spawn, CombatSim Combat);

internal sealed record GameReplayCorpus(
    string SourceKind,
    int SourceCount,
    List<GameReplay> Replays,
    List<string> InvalidPayloads,
    IReadOnlyList<CorpusSourceArtifact> SourceArtifacts
)
{
    private const string BundleSampleLimitEnvironmentVariable = "BPP_BUNDLE_CORPUS_LIMIT";
    private const int DefaultBundleSampleLimit = 100;

    internal static GameReplayCorpus Load(string corpusPath)
    {
        var bundlePaths = Directory
            .EnumerateFiles(corpusPath, "*.bundle", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Take(BundleSampleLimit())
            .ToArray();
        return bundlePaths.Length > 0
            ? LoadBundleCorpus(bundlePaths)
            : LoadReplayPayloadCorpus(corpusPath);
    }

    private static int BundleSampleLimit()
    {
        var configured = Environment.GetEnvironmentVariable(BundleSampleLimitEnvironmentVariable);
        return int.TryParse(configured, out var limit) && limit > 0
            ? limit
            : DefaultBundleSampleLimit;
    }

    private static GameReplayCorpus LoadReplayPayloadCorpus(string corpusPath)
    {
        var store = new CombatReplayPayloadStore(corpusPath);
        var battleIds = store.ListBattleIds().Order(StringComparer.Ordinal).ToArray();
        if (battleIds.Length == 0)
            throw new InvalidOperationException($"Replay corpus is empty: {corpusPath}");

        var replays = new List<GameReplay>();
        var invalidPayloads = new List<string>();
        foreach (var battleId in battleIds)
        {
            var loaded = store.LoadDetailed(battleId);
            if (loaded.Status != FileBackedPayloadLoadStatus.Loaded || loaded.Payload == null)
            {
                invalidPayloads.Add($"{battleId}:{loaded.Status}");
                continue;
            }
            AddReplay(
                replays,
                invalidPayloads,
                battleId,
                loaded.Payload.SpawnMessageBytes,
                loaded.Payload.CombatMessageBytes
            );
        }

        return new GameReplayCorpus(
            "replay_payloads",
            battleIds.Length,
            replays,
            invalidPayloads,
            battleIds.Select(battleId => new CorpusSourceArtifact(battleId, null)).ToArray()
        );
    }

    private static GameReplayCorpus LoadBundleCorpus(IReadOnlyList<string> bundlePaths)
    {
        var replays = new List<GameReplay>();
        var invalidPayloads = new List<string>();
        var sourceArtifacts = new List<CorpusSourceArtifact>();
        var seenBattleIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bundlePath in bundlePaths)
        {
            var bundleName = Path.GetFileName(bundlePath);
            byte[] bundleBytes;
            try
            {
                bundleBytes = ReadBytes(bundlePath);
                sourceArtifacts.Add(
                    new CorpusSourceArtifact(
                        bundleName,
                        Convert.ToHexString(SHA256.HashData(bundleBytes)).ToLowerInvariant()
                    )
                );
            }
            catch (Exception exception)
            {
                invalidPayloads.Add($"{bundleName}:{exception.GetType().Name}");
                continue;
            }

            var opened = RunBundleV6Contract.Open(bundleBytes);
            if (opened.Value == null)
            {
                invalidPayloads.Add($"{bundleName}:{opened.FailureKind}");
                continue;
            }

            foreach (var battle in opened.Value.Payload.Battles)
            {
                if (
                    string.IsNullOrWhiteSpace(battle.BattleId)
                    || battle.Replay
                        is not {
                            SpawnMessageBytes.Length: > 0,
                            CombatMessageBytes.Length: > 0
                        } replay
                    || !seenBattleIds.Add(battle.BattleId)
                )
                    continue;

                AddReplay(
                    replays,
                    invalidPayloads,
                    battle.BattleId,
                    replay.SpawnMessageBytes,
                    replay.CombatMessageBytes
                );
            }
        }

        if (replays.Count == 0)
            throw new InvalidOperationException(
                "Sampled run bundles contained no replay payloads."
            );
        return new GameReplayCorpus(
            "raw_v5_bundles",
            bundlePaths.Count,
            replays,
            invalidPayloads,
            sourceArtifacts.OrderBy(artifact => artifact.Name, StringComparer.Ordinal).ToArray()
        );
    }

    private static byte[] ReadBytes(string path)
    {
        using var file = File.OpenRead(path);
        using var buffer = new MemoryStream();
        file.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static void AddReplay(
        ICollection<GameReplay> replays,
        ICollection<string> invalidPayloads,
        string battleId,
        ReadOnlyMemory<byte> spawnBytes,
        ReadOnlyMemory<byte> combatBytes
    )
    {
        try
        {
            var spawnMessage = MessagePackSerializer.Deserialize<NetMessageGameSim>(
                spawnBytes,
                MessagePackConfig.Options
            );
            var combatMessage = MessagePackSerializer.Deserialize<NetMessageCombatSim>(
                combatBytes,
                MessagePackConfig.Options
            );
            replays.Add(new GameReplay(battleId, spawnMessage.Data, combatMessage.Data));
        }
        catch (Exception exception)
        {
            invalidPayloads.Add($"{battleId}:{exception.GetType().Name}");
        }
    }
}
