#nullable enable
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public sealed record GhostLobbyNoticeAccountState(
    bool Initialized,
    string? SeenCursor,
    string? SeenNewestId,
    long UpdatedAtMs,
    string? SeedCursor = null,
    bool CatchUpPending = false,
    long? ReadCutoffMs = null
);

public sealed class GhostLobbyNoticeStore
{
    private const int CurrentVersion = 2;
    private const int MaxStoredAccounts = 16;

    private readonly string _filePath;
    private readonly Action<string, string> _replaceFile;
    private readonly object _gate = new();

    public GhostLobbyNoticeStore(string filePath)
        : this(filePath, DefaultReplaceFile) { }

    internal GhostLobbyNoticeStore(string filePath, Action<string, string> replaceFile)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("State file path is required.", nameof(filePath));
        _filePath = filePath;
        _replaceFile = replaceFile ?? throw new ArgumentNullException(nameof(replaceFile));
    }

    public GhostLobbyNoticeAccountState Load(string accountId)
    {
        var key = NormalizeAccountId(accountId);
        if (key == null)
            return new GhostLobbyNoticeAccountState(false, null, null, 0);

        lock (_gate)
        {
            var map = ReadAllUnsafe();
            return map.TryGetValue(key, out var state)
                ? state
                : new GhostLobbyNoticeAccountState(false, null, null, 0);
        }
    }

    public bool Save(string accountId, GhostLobbyNoticeAccountState state)
    {
        var key = NormalizeAccountId(accountId);
        if (key == null || state == null)
            return false;

        lock (_gate)
        {
            var map = ReadAllUnsafe();
            var normalizedCutoff =
                state.Initialized && state.ReadCutoffMs is > 0 ? state.ReadCutoffMs : null;
            map[key] = new GhostLobbyNoticeAccountState(
                state.Initialized,
                state.Initialized ? NormalizeOptional(state.SeenCursor) : null,
                NormalizeOptional(state.SeenNewestId),
                Math.Max(0, state.UpdatedAtMs),
                state.Initialized ? null : NormalizeOptional(state.SeedCursor),
                state.Initialized && state.CatchUpPending,
                normalizedCutoff
            );
            PruneOldest(map);
            return WriteAllAtomicUnsafe(map);
        }
    }

    private Dictionary<string, GhostLobbyNoticeAccountState> ReadAllUnsafe()
    {
        var result = new Dictionary<string, GhostLobbyNoticeAccountState>(StringComparer.Ordinal);
        if (!File.Exists(_filePath))
            return result;

        try
        {
            string raw;
            using (
                var stream = new FileStream(
                    _filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite
                )
            )
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                raw = reader.ReadToEnd();

            if (string.IsNullOrWhiteSpace(raw))
                return result;

            var root = JObject.Parse(raw);
            if (root["accounts"] is not JObject accounts)
                return result;

            foreach (var prop in accounts.Properties())
            {
                var key = NormalizeAccountId(prop.Name);
                if (key == null || prop.Value is not JObject entry)
                    continue;

                var initializedToken = entry["initialized"];
                var seenCursor = ReadOptionalString(entry, "seen_cursor");
                var seedCursor = ReadOptionalString(entry, "seed_cursor");
                var initialized =
                    initializedToken?.Type == JTokenType.Boolean
                        ? initializedToken.Value<bool>()
                        : seenCursor != null;
                var seenNewestId = ReadOptionalString(entry, "seen_newest_id");
                var catchUpPending =
                    entry["catch_up_pending"]?.Type == JTokenType.Boolean
                    && entry["catch_up_pending"]!.Value<bool>();
                var readCutoffRaw = ReadNonNegativeInt64(entry["read_cutoff_ms"]);
                long? readCutoffMs = initialized && readCutoffRaw > 0 ? readCutoffRaw : null;
                var updatedAtMs = ReadNonNegativeInt64(entry["updated_at_ms"]);
                result[key] = new GhostLobbyNoticeAccountState(
                    initialized,
                    initialized ? seenCursor : null,
                    seenNewestId,
                    updatedAtMs,
                    initialized ? null : seedCursor,
                    initialized && catchUpPending,
                    readCutoffMs
                );
            }
        }
        catch
        {
            result.Clear();
        }

        return result;
    }

    private bool WriteAllAtomicUnsafe(Dictionary<string, GhostLobbyNoticeAccountState> map)
    {
        string? tempPath = null;
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var accounts = new JObject();
            foreach (var kv in map)
            {
                accounts[kv.Key] = new JObject
                {
                    ["initialized"] = kv.Value.Initialized,
                    ["seen_cursor"] =
                        kv.Value.SeenCursor != null
                            ? new JValue(kv.Value.SeenCursor)
                            : JValue.CreateNull(),
                    ["seed_cursor"] =
                        kv.Value.SeedCursor != null
                            ? new JValue(kv.Value.SeedCursor)
                            : JValue.CreateNull(),
                    ["seen_newest_id"] =
                        kv.Value.SeenNewestId != null
                            ? new JValue(kv.Value.SeenNewestId)
                            : JValue.CreateNull(),
                    ["catch_up_pending"] = kv.Value.CatchUpPending,
                    ["read_cutoff_ms"] = kv.Value.ReadCutoffMs is > 0
                        ? new JValue(kv.Value.ReadCutoffMs.Value)
                        : JValue.CreateNull(),
                    ["updated_at_ms"] = kv.Value.UpdatedAtMs,
                };
            }

            var root = new JObject { ["version"] = CurrentVersion, ["accounts"] = accounts };
            var json = root.ToString(Formatting.None);

            tempPath = _filePath + ".tmp." + Guid.NewGuid().ToString("N");
            using (
                var stream = new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                )
            )
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(true);
            }

            _replaceFile(tempPath, _filePath);
            tempPath = null;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (tempPath != null)
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch { }
            }
        }
    }

    // Never delete the destination before replacement succeeds so an I/O failure keeps prior state intact.
    private static void DefaultReplaceFile(string sourcePath, string destinationPath)
    {
        if (File.Exists(destinationPath))
            File.Replace(sourcePath, destinationPath, destinationBackupFileName: null);
        else
            File.Move(sourcePath, destinationPath);
    }

    private static void PruneOldest(Dictionary<string, GhostLobbyNoticeAccountState> map)
    {
        while (map.Count > MaxStoredAccounts)
        {
            string? oldestKey = null;
            var oldestTs = long.MaxValue;
            foreach (var kv in map)
            {
                if (
                    oldestKey == null
                    || kv.Value.UpdatedAtMs < oldestTs
                    || (
                        kv.Value.UpdatedAtMs == oldestTs
                        && string.CompareOrdinal(kv.Key, oldestKey) < 0
                    )
                )
                {
                    oldestKey = kv.Key;
                    oldestTs = kv.Value.UpdatedAtMs;
                }
            }
            if (oldestKey == null)
                break;
            map.Remove(oldestKey);
        }
    }

    private static string? NormalizeAccountId(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static string? NormalizeOptional(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static string? ReadOptionalString(JObject source, string name)
    {
        var token = source[name];
        if (token == null || token.Type != JTokenType.String)
            return null;
        return NormalizeOptional(token.Value<string>());
    }

    private static long ReadNonNegativeInt64(JToken? token)
    {
        if (token == null || token.Type != JTokenType.Integer)
            return 0;
        var value = token.Value<long>();
        return value > 0 ? value : 0;
    }
}
