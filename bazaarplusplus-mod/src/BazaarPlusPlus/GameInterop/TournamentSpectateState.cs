#nullable enable
using System.Linq.Expressions;
using System.Reflection;
using BazaarGameClient.Domain.Models;
using BazaarGameShared.Domain.Core.Types;
using TheBazaar;
using TheBazaar.AppFramework;

namespace BazaarPlusPlus.GameInterop;

internal static class TournamentSpectateState
{
    private const string SpectatorServiceTypeName = "Networking.TournamentSpectatorService";
    private const string StartSpectateAppStateTypeName =
        "TheBazaar.StartTournamentSpectateAppState";
    private const string DefeatSpectateFlowTypeName = "TheBazaar.TournamentDefeatSpectateFlow";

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

    private static readonly Type? DefeatSpectateFlowType = typeof(AppState).Assembly.GetType(
        DefeatSpectateFlowTypeName,
        throwOnError: false
    );

    private static readonly Func<bool>? ReadHasDeferredEndRun = BuildStaticPropertyReader<bool>(
        DefeatSpectateFlowType,
        "HasDeferredEndRun"
    );

    private static readonly Func<Player?>? ReadDeferredFinalPlayer =
        BuildStaticPropertyReader<Player?>(DefeatSpectateFlowType, "DeferredFinalPlayer");

    private static readonly Func<uint>? ReadDeferredVictories = BuildStaticPropertyReader<uint>(
        DefeatSpectateFlowType,
        "DeferredVictories"
    );

    internal static bool HasNativeSpectateTypes =>
        SpectatorServiceType != null
        && ReadIsSpectating != null
        && StartSpectateAppStateType != null;

    internal static bool HasNativeDeferredEndRunTypes =>
        DefeatSpectateFlowType != null
        && ReadHasDeferredEndRun != null
        && ReadDeferredFinalPlayer != null
        && ReadDeferredVictories != null;

    internal static bool IsSpectating()
    {
        try
        {
            return IsSpectating(AppState.CurrentState, Services._serviceMap, IsLiveServiceObject);
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsSpectating(
        object? currentAppState,
        IReadOnlyDictionary<Type, object>? serviceMap
    ) => IsSpectating(currentAppState, serviceMap, IsLiveServiceObject);

    internal static bool IsSpectating(
        object? currentAppState,
        IReadOnlyDictionary<Type, object>? serviceMap,
        Func<object, bool> isServiceAlive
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
            || !isServiceAlive(service)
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

    internal static bool HasDeferredEndRun()
    {
        if (ReadHasDeferredEndRun == null)
            return false;

        try
        {
            return ReadHasDeferredEndRun();
        }
        catch
        {
            return false;
        }
    }

    internal static (EHero? Hero, int? Victories)? TryReadDeferredEndRun()
    {
        if (!HasDeferredEndRun())
            return null;

        try
        {
            var hero = ReadDeferredFinalPlayer?.Invoke()?.Hero;
            int? victories =
                ReadDeferredVictories != null ? unchecked((int)ReadDeferredVictories()) : null;
            return (hero, victories);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsLiveServiceObject(object service)
    {
        if (service is not UnityEngine.Object unityObject)
            return true;

        try
        {
            return unityObject != null;
        }
        catch (TypeInitializationException)
        {
            // Outside the Unity player runtime (e.g., .NET test hosts), UnityEngine.Object..cctor()
            // cannot invoke native ECalls; fall back to the CLR non-null check already performed.
            return true;
        }
    }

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

    private static Func<T>? BuildStaticPropertyReader<T>(Type? declaringType, string propertyName)
    {
        var property = declaringType?.GetProperty(
            propertyName,
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        );
        if (property?.GetMethod == null || !typeof(T).IsAssignableFrom(property.PropertyType))
            return null;

        var access = Expression.Property(null, property);
        Expression body =
            property.PropertyType == typeof(T) ? access : Expression.Convert(access, typeof(T));
        return Expression.Lambda<Func<T>>(body).Compile();
    }
}
