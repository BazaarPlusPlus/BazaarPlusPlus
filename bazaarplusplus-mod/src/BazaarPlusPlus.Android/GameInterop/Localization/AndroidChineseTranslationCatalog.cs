using System.Security.Cryptography;
using System.Text;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Localization;
using Il2CppBazaarGameShared.Domain.Core;
using Il2CppTheBazaar.DataManagement;
using Microsoft.Data.Sqlite;

namespace BazaarPlusPlus.Android.GameInterop;

// Tooltip renders and host retirement both run on the Unity thread. Cache the raw Simplified
// text so changing the script setting never needs another query.
internal static class AndroidChineseTranslationCatalog
{
    private static readonly Dictionary<string, string?> Cache = new(StringComparer.Ordinal);
    private static (string Path, long Length, DateTime LastWrite)? _database;

    internal static string? TryResolve(TLocalizableText? token)
    {
        var source = token?.Text;
        if (string.IsNullOrWhiteSpace(source))
            return null;
        string? cachePath;
        try
        {
            cachePath = DataManifestActions.Translations?.GetCachePath();
        }
        catch (Exception exception)
        {
            Reset();
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.BilingualItemNames,
                    "bilingual_item_names.catalog.degraded",
                    storm: ["reason_code"]
                ),
                exception,
                ("reason_code", BilingualLogReasonCode.DatabaseUnavailable)
            );
            return null;
        }
        if (string.IsNullOrWhiteSpace(cachePath))
        {
            Reset();
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.BilingualItemNames,
                    "bilingual_item_names.catalog.degraded",
                    storm: ["reason_code"]
                ),
                ("reason_code", BilingualLogReasonCode.DatabaseUnavailable)
            );
            return null;
        }
        return TryResolve(source, Path.Combine(cachePath, "zh-CN.bytes"));
    }

    internal static string? TryResolve(string? source, string path)
    {
        if (string.IsNullOrWhiteSpace(source))
            return null;

        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                Reset();
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.BilingualItemNames,
                        "bilingual_item_names.catalog.degraded",
                        storm: ["reason_code"]
                    ),
                    ("reason_code", BilingualLogReasonCode.DatabaseUnavailable)
                );
                return null;
            }

            var version = (file.FullName, file.Length, file.LastWriteTimeUtc);
            if (_database != version)
            {
                Cache.Clear();
                _database = version;
            }
            if (Cache.TryGetValue(source, out var cached))
                return cached;

            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = path,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString()
            );
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT text FROM translation WHERE hash = $hash LIMIT 1";
            var hash = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(source)));
            command.Parameters.AddWithValue("$hash", hash);
            var text = command.ExecuteScalar() as string;
            return Cache[source] = string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception exception)
        {
            Reset();
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.BilingualItemNames,
                    "bilingual_item_names.catalog.degraded",
                    storm: ["reason_code"]
                ),
                exception,
                ("reason_code", BilingualLogReasonCode.QueryException)
            );
            return null;
        }
    }

    internal static void Reset()
    {
        _database = null;
        Cache.Clear();
    }
}
