#nullable enable
using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.TempoNet.Enums;
using BazaarGameShared.TempoNet.Models;
using BazaarPlusPlus.Core.GameState;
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

    private static readonly FieldInfo? Sdk = AccountSessionType?.GetField(
        "_sdk",
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
    );
    private static readonly MethodInfo? GetHeroRanking = Sdk?.FieldType.GetMethod("GetHeroRanking");
    private static readonly Type? SdkHero = GetHeroRanking?.GetParameters()[0].ParameterType;
    private static readonly MethodInfo? ListRankings = Sdk?.FieldType.GetMethod(
        "ListRankings",
        Type.EmptyTypes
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

    public static bool TryGetPlayerRankSnapshot(out string? rank, out int? rating) =>
        TryGetPlayerRankSnapshot(null, out rank, out rating, out _);

    public static bool TryGetPlayerRankSnapshot(
        string? hero,
        out string? rank,
        out int? rating,
        out int? peakRating
    )
    {
        try
        {
            TryGetPlayerRankSnapshot(out rank, out rating, out _);
            peakRating = LegacyRank == null ? rating : null;
            var name = RankSnapshot.SdkHeroName(hero);
            if (
                LegacyRank == null
                && name != null
                && SdkHero != null
                && GetAccountSession() is { } session
                && Sdk?.GetValue(session) is { } sdk
                && Enum.IsDefined(SdkHero, name)
            )
            {
                var ranking = GetHeroRanking!.Invoke(sdk, new[] { Enum.Parse(SdkHero, name) });
                rating = ReadNullableIntMember(ranking, "Score");
            }
            return rank != null || rating.HasValue || peakRating.HasValue;
        }
        catch
        {
            rank = null;
            rating = peakRating = null;
            return false;
        }
    }

    // The SDK can publish or mutate a below-Legendary standing without a rating or hero list.
    internal readonly struct RankingCache(object? peak, object? rankings, object? standing)
    {
        private readonly object? _peak = peak;
        private readonly object? _rankings = rankings;
        private readonly string? _rank = ReadMember(standing, "Rank")?.ToString();
        private readonly int? _division = ReadNullableIntMember(
            ReadMember(standing, "Progress"),
            "Division"
        );

        internal bool ChangedFrom(RankingCache previous) =>
            !ReferenceEquals(_peak, previous._peak)
            || !ReferenceEquals(_rankings, previous._rankings)
            || _rank != previous._rank
            || _division != previous._division;
    }

    private static RankingCache ReadRankingCache()
    {
        var session = GetAccountSession();
        var sdk = session == null ? null : Sdk?.GetValue(session);
        return new RankingCache(
            ReadMember(session, "RatingRanking"),
            sdk == null ? null : ListRankings?.Invoke(sdk, null),
            ReadMember(session, "RankStanding")
        );
    }

    public static IDisposable SubscribeRankRefreshed(Action onRefreshed)
    {
        if (LegacyRank != null)
        {
            Action<PlayerRankResponse> listener = _ => onRefreshed();
            LegacyRank.Subscribe(listener);
            return new RankSubscription(() => LegacyRank.Unsubscribe(listener));
        }

        // A loss can replace only the rankings list. Ignore profile-only notifications.
        var previous = ReadRankingCache();
        Action<PlayerProfile> profileUpdated = _ =>
        {
            var current = ReadRankingCache();
            if (!current.ChangedFrom(previous))
                return;
            previous = current;
            onRefreshed();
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

    public static string? HeroIdFromClientHero(EHero hero) =>
        hero == EHero.Common ? null : RankSnapshot.SdkHeroName(hero.ToString()) ?? hero.ToString();

    public static bool TryGetRankDisplayData(
        string? selectedHeroId,
        bool isRandomHero,
        out RankDisplayData data
    )
    {
        data = null!;
        try
        {
            string? rank = null;
            var division = 0;
            int? overallPosition = null;
            int? overallPeak = null;
            var heroes = new List<HeroRankingRecord>();
            HeroRankingRecord? selectedHero = null;
            var normalizedSelected = RankSnapshot.SdkHeroName(selectedHeroId);

            if (LegacyRank != null)
            {
                if (LegacyRank.HasData)
                {
                    var response = LegacyRank.Value;
                    rank = response.Rank.ToString();
                    division = ReadNullableIntMember(response, "Division") ?? 0;
                    overallPeak = response.Rating;
                }
                TryGetPlayerLeaderboardPosition(out overallPosition);
            }
            else
            {
                var session = GetAccountSession();
                if (session == null)
                    return false;

                var standing = ReadMember(session, "RankStanding");
                var rankName = ReadMember(standing, "Rank")?.ToString();
                if (
                    !string.IsNullOrWhiteSpace(rankName)
                    && !string.Equals(rankName, "Unknown", StringComparison.OrdinalIgnoreCase)
                )
                    rank = rankName;
                division = ReadNullableIntMember(ReadMember(standing, "Progress"), "Division") ?? 0;

                var ratingRanking = ReadMember(session, "RatingRanking");
                overallPeak = ReadNullableIntMember(ratingRanking, "Score");
                overallPosition = ReadNullableIntMember(ratingRanking, "Position");

                var sdk = Sdk?.GetValue(session);
                if (sdk != null && ListRankings?.Invoke(sdk, null) is IEnumerable rankingItems)
                {
                    foreach (var item in rankingItems)
                    {
                        var heroValue = ReadMember(item, "Hero");
                        if (heroValue == null)
                            continue;
                        var rawHero = heroValue.ToString();
                        var canonicalHero = RankSnapshot.SdkHeroName(rawHero);
                        if (string.IsNullOrWhiteSpace(canonicalHero))
                            continue;
                        var score = ReadNullableIntMember(item, "Score") ?? 0;
                        var position = ReadNullableIntMember(item, "Position");
                        var record = new HeroRankingRecord(canonicalHero!, score, position);
                        heroes.Add(record);
                        if (
                            !isRandomHero
                            && normalizedSelected != null
                            && string.Equals(
                                canonicalHero,
                                normalizedSelected,
                                StringComparison.OrdinalIgnoreCase
                            )
                        )
                            selectedHero = record;
                    }
                }

                if (
                    !isRandomHero
                    && selectedHero == null
                    && normalizedSelected != null
                    && sdk != null
                    && SdkHero != null
                    && GetHeroRanking != null
                    && Enum.IsDefined(SdkHero, normalizedSelected)
                )
                {
                    var ranking = GetHeroRanking.Invoke(
                        sdk,
                        new[] { Enum.Parse(SdkHero, normalizedSelected) }
                    );
                    if (ranking != null)
                    {
                        var score = ReadNullableIntMember(ranking, "Score") ?? 0;
                        var position = ReadNullableIntMember(ranking, "Position");
                        selectedHero = new HeroRankingRecord(normalizedSelected, score, position);
                        if (score > 0)
                            heroes.Add(selectedHero);
                    }
                }
            }

            if (
                rank == null
                && !overallPeak.HasValue
                && !overallPosition.HasValue
                && heroes.Count == 0
            )
                return false;

            data = new RankDisplayData(
                rank,
                division,
                overallPosition,
                overallPeak,
                normalizedSelected ?? selectedHeroId,
                selectedHero,
                heroes,
                isRandomHero
            );
            return true;
        }
        catch
        {
            data = null!;
            return false;
        }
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
