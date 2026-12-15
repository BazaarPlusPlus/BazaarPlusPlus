#nullable enable
using System.Linq.Expressions;
using System.Reflection;
using TheBazaar;
using TheBazaar.AppFramework;

namespace BazaarPlusPlus.GameInterop;

internal static class TournamentSpectateState
{
    private const string SpectatorServiceTypeName = "Networking.TournamentSpectatorService";
    private const string StartSpectateAppStateTypeName =
        "TheBazaar.StartTournamentSpectateAppState";

    private static readonly Type? SpectatorServiceType = typeof(AppState).Assembly.GetType(
        SpectatorServiceTypeName,
        throwOnError: false
    );

    private static readonly PropertyInfo? IsSpectatingProperty = SpectatorServiceType?.GetProperty(
        "IsSpectating",
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
    );

    private static readonly Func<object, bool>? ReadIsSpectating = BuildIsSpectatingReader(
        SpectatorServiceType,
        IsSpectatingProperty
    );

    private static readonly Type? StartSpectateAppStateType = typeof(AppState).Assembly.GetType(
        StartSpectateAppStateTypeName,
        throwOnError: false
    );

    internal static bool HasNativeSpectateTypes =>
        SpectatorServiceType != null
        && ReadIsSpectating != null
        && StartSpectateAppStateType != null;

    internal static bool IsSpectating()
    {
        try
        {
            return IsSpectating(AppState.CurrentState, Services._serviceMap);
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsSpectating(
        object? currentAppState,
        IReadOnlyDictionary<Type, object>? serviceMap
    )
    {
        if (IsStartSpectateAppState(currentAppState))
            return true;

        if (SpectatorServiceType == null || ReadIsSpectating == null || serviceMap == null)
            return false;

        if (
            !serviceMap.TryGetValue(SpectatorServiceType, out var service)
            || service == null
            || !SpectatorServiceType.IsInstanceOfType(service)
        )
            return false;

        try
        {
            return ReadIsSpectating(service);
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsStartSpectateAppState(object? appState) =>
        StartSpectateAppStateType != null
        && appState != null
        && StartSpectateAppStateType.IsInstanceOfType(appState);

    private static Func<object, bool>? BuildIsSpectatingReader(
        Type? serviceType,
        PropertyInfo? property
    )
    {
        if (
            serviceType == null
            || property?.GetMethod == null
            || property.PropertyType != typeof(bool)
        )
            return null;

        var instance = Expression.Parameter(typeof(object), "service");
        var typedInstance = Expression.Convert(instance, serviceType);
        var access = Expression.Property(typedInstance, property);
        return Expression.Lambda<Func<object, bool>>(access, instance).Compile();
    }
}
