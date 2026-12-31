#nullable enable
using System.Collections;
using System.Reflection;
using BazaarPlusPlus.Core.Cards;

namespace BazaarPlusPlus.GameInterop;

// Atlas is absent on older releases. Use the same session and sync operation as AtlasItemsController.
internal sealed class NativeAtlas(object session, MethodInfo entries, MethodInfo refresh)
{
    private const BindingFlags Instance =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static NativeAtlas? TryOpen(object session)
    {
        var type = session.GetType();
        if (
            type.GetMethod("AtlasEntries", Instance) is not { } list
            || type.GetMethod("RefreshAtlas", Instance) is not { } sync
            || type.GetMethod("CanUse", Instance) is not { } canUse
        )
            return null;
        var screen = Enum.Parse(canUse.GetParameters()[0].ParameterType, "Atlas");
        return canUse.Invoke(session, [screen]) is true
            ? new NativeAtlas(session, list, sync)
            : null;
    }

    internal bool IsCurrent(long version) =>
        ReferenceEquals(session, BppClientCacheBridge.GetAccountSession())
        && BppClientCacheBridge.ReadMember(session, "SessionVersion") is long current
        && current == version;

    internal Task Sync(long version, CancellationToken token) =>
        (Task)refresh.Invoke(session, [version, token])!;

    internal IReadOnlyDictionary<Guid, int>? Read()
    {
        var result = new Dictionary<Guid, int>();
        var type = entries.GetParameters()[0].ParameterType;
        foreach (var category in AtlasStampCategories.All)
        {
            var key = Enum.Parse(type, category);
            if (entries.Invoke(session, [key]) is not IEnumerable rows)
                continue;
            foreach (var entry in rows)
            {
                var card = BppClientCacheBridge.ReadMember(entry, "Card");
                if (
                    BppClientCacheBridge.ReadMember(card, "SourceId") is not Guid id
                    || id == Guid.Empty
                )
                    continue;
                var tier = BppClientCacheBridge.ReadMember(entry, "Tier");
                var rank =
                    tier == null
                        ? 0
                        : Convert.ToInt32(tier, System.Globalization.CultureInfo.InvariantCulture);
                if (rank is >= 0 and <= 5)
                    result[id] = rank;
            }
        }
        return result.Count == 0 ? null : result;
    }
}
