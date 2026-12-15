#nullable enable
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using BazaarGameShared.TempoNet.Enums;
using BazaarGameShared.TempoNet.Models;
using HarmonyLib;
using TheBazaar;
using TheBazaar.AppFramework;

namespace BazaarPlusPlus.GameInterop;

internal static class BppClientCacheBridge
{
    private static readonly ConcurrentDictionary<
        (Type Type, string MemberName, BindingFlags Flags),
        MemberAccessor
    > MemberAccessors = new();
    private static readonly Observable<PlayerRankResponse>? LegacyRank =
        ReadStaticMember(typeof(ClientCache), "Rank") as Observable<PlayerRankResponse>;
    private static readonly Type? AccountSessionType = typeof(ClientCache).Assembly.GetType(
        "TheBazaar.Auth.AccountSessionCoordinator"
    );

    public static string? TryGetProfileUsername()
    {
        var profile = TryGetProfileValue();
        return profile == null ? null : ReadStringMember(profile, "Username");
    }

    public static string? TryGetProfileAccountId()
    {
        var profile = TryGetProfileValue();
        if (profile != null)
        {
            var accountId = ReadMember(profile, "AccountId");
            if (TryFormatProfileAccountId(accountId, out var formatted))
                return formatted;
        }

        return TryGetSdkAccountId();
    }

    private static string? TryGetSdkAccountId()
    {
        try
        {
            var session = GetAccountSession();
            if (session == null)
                return null;

            return ReadMember(session, "AccountId") is long accountId && accountId > 0
                ? accountId.ToString(CultureInfo.InvariantCulture)
                : null;
        }
        catch
        {
            return null;
        }
    }

    internal static bool TryFormatProfileAccountId(object? value, out string formatted)
    {
        formatted = string.Empty;
        if (value == null)
            return false;

        if (value is Guid guid)
        {
            if (guid == Guid.Empty)
                return false;
            formatted = guid.ToString();
            return true;
        }

        if (value is long longId)
        {
            if (longId <= 0)
                return false;
            formatted = longId.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        var text = value.ToString()?.Trim();
        if (string.IsNullOrWhiteSpace(text))
            return false;

        if (Guid.TryParse(text, out var parsed) && parsed == Guid.Empty)
            return false;

        formatted = text!;
        return true;
    }

    public static string? TryGetProfileDisplayUsername()
    {
        var profile = TryGetProfileValue();
        if (profile == null)
            return null;

        try
        {
            var method = AccessTools.Method(profile.GetType(), "GetDisplayUsername");
            var displayName = method?.Invoke(profile, null) as string;
            if (!string.IsNullOrWhiteSpace(displayName))
                return displayName;
        }
        catch { }

        return ReadStringMember(profile, "Username");
    }

    public static bool TryGetPlayerRankSnapshot(
        out string? rank,
        out int? rating,
        out ERank? rankEnum
    )
    {
        rank = null;
        rating = null;
        rankEnum = null;

        if (LegacyRank != null)
        {
            if (!LegacyRank.HasData)
                return false;

            var response = LegacyRank.Value;
            rankEnum = response.Rank;
            rating = response.Rating;
        }
        else
        {
            var session = GetAccountSession();
            var standing = ReadMember(session, "RankStanding");
            if (Enum.TryParse(ReadMember(standing, "Rank")?.ToString(), out ERank parsedRank))
                rankEnum = parsedRank;
            rating = ReadNullableIntMember(ReadMember(session, "RatingRanking"), "Score");
        }
        rank = rankEnum?.ToString();
        return rankEnum.HasValue || rating.HasValue;
    }

    public static bool TryGetPlayerRankSnapshot(out string? rank, out int? rating)
    {
        try
        {
            return TryGetPlayerRankSnapshot(out rank, out rating, out _);
        }
        catch
        {
            rank = null;
            rating = null;
            return false;
        }
    }

    public static IDisposable SubscribeRankRefreshed(Action<string?, int?> onRefreshed)
    {
        if (LegacyRank != null)
        {
            Action<PlayerRankResponse> listener = response =>
                onRefreshed(response.Rank.ToString(), response.Rating);
            LegacyRank.Subscribe(listener);
            return new RankSubscription(() => LegacyRank.Unsubscribe(listener));
        }

        // The SDK replaces RatingRanking on sync, then the coordinator publishes the profile.
        // Profile-only changes must not complete a Run with its pre-refresh rating.
        var previousRanking = ReadMember(GetAccountSession(), "RatingRanking");
        Action<PlayerProfile> profileUpdated = _ =>
        {
            var ranking = ReadMember(GetAccountSession(), "RatingRanking");
            if (ReferenceEquals(previousRanking, ranking))
                return;
            previousRanking = ranking;
            if (ranking != null && TryGetPlayerRankSnapshot(out var rank, out var rating))
                onRefreshed(rank, rating);
        };
        ClientCache.Profile.Subscribe(profileUpdated);
        return new RankSubscription(() => ClientCache.Profile.Unsubscribe(profileUpdated));
    }

    private sealed class RankSubscription(Action unsubscribe) : IDisposable
    {
        public void Dispose() => unsubscribe();
    }

    private static object? GetAccountSession() =>
        AccountSessionType != null
        && Services._serviceMap.TryGetValue(AccountSessionType, out var session)
            ? session
            : null;

    public static bool TryGetPlayerLeaderboardPosition(out int? position)
    {
        if (LegacyRank == null)
        {
            position = ReadNullableIntMember(
                ReadMember(GetAccountSession(), "RatingRanking"),
                "Position"
            );
            return position.HasValue;
        }

        position = null;

        if (!TryGetObservableValue("Leaderboard", out var hasData, out var value) || !hasData)
            return false;

        position =
            ReadNullableIntMember(value, "position") ?? ReadNullableIntMember(value, "Position");
        return position.HasValue;
    }

    private static object? TryGetProfileValue()
    {
        return TryGetObservableValue("Profile", out _, out var value) ? value : null;
    }

    private static bool TryGetObservableValue(
        string memberName,
        out bool hasData,
        out object? value
    )
    {
        hasData = false;
        value = null;

        try
        {
            var observable = ReadStaticMember(typeof(ClientCache), memberName);
            if (observable == null)
                return false;

            hasData = ReadBoolMember(observable, "HasData") ?? false;
            value = ReadMember(observable, "Value");
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static object? ReadStaticMember(Type type, string memberName)
    {
        const BindingFlags flags =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        return GetMemberAccessor(type, memberName, flags).GetValue(null);
    }

    private static object? ReadMember(object? instance, string memberName)
    {
        if (instance == null)
            return null;

        var type = instance.GetType();
        const BindingFlags flags =
            BindingFlags.Public
            | BindingFlags.NonPublic
            | BindingFlags.Instance
            | BindingFlags.Static;
        return GetMemberAccessor(type, memberName, flags).GetValue(instance);
    }

    private static MemberAccessor GetMemberAccessor(
        Type type,
        string memberName,
        BindingFlags flags
    )
    {
        // A value-tuple key and a static factory: History reads the profile through here every
        // second, so a lookup allocates neither a key string nor a closure.
        return MemberAccessors.GetOrAdd(
            (type, memberName, flags),
            static key => new MemberAccessor(
                key.Type.GetProperty(key.MemberName, key.Flags),
                key.Type.GetField(key.MemberName, key.Flags)
            )
        );
    }

    private static string? ReadStringMember(object? instance, string memberName)
    {
        return ReadMember(instance, memberName) as string;
    }

    private static bool? ReadBoolMember(object? instance, string memberName)
    {
        var value = ReadMember(instance, memberName);
        if (value is bool boolValue)
            return boolValue;

        return value == null ? null
            : bool.TryParse(value.ToString(), out var parsed) ? parsed
            : null;
    }

    private static int? ReadNullableIntMember(object? instance, string memberName)
    {
        var value = ReadMember(instance, memberName);
        if (value is int intValue)
            return intValue;

        return value == null ? null
            : int.TryParse(value.ToString(), out var parsed) ? parsed
            : null;
    }

    private sealed class MemberAccessor
    {
        private readonly PropertyInfo? _property;
        private readonly FieldInfo? _field;

        internal MemberAccessor(PropertyInfo? property, FieldInfo? field)
        {
            _property = property;
            _field = field;
        }

        internal object? GetValue(object? instance)
        {
            if (_property != null)
                return _property.GetValue(instance, null);

            return _field?.GetValue(instance);
        }
    }
}
