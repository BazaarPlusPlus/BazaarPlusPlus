#nullable enable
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

    private static readonly MethodInfo? IsSpectatingGetter =
        SpectatorServiceType != null
        && !SpectatorServiceType.IsValueType
        && IsSpectatingProperty?.GetMethod is { IsStatic: false } getter
        && IsSpectatingProperty.PropertyType == typeof(bool)
            ? getter
            : null;

    private static volatile BoundSpectatingReader? _boundSpectatingReader;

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
        && IsSpectatingGetter != null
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

    internal static bool IsSpectatingOrFailClosed()
    {
        try
        {
            var currentAppState = AppState.CurrentState;
            if (IsStartSpectateAppState(currentAppState))
                return true;

            var serviceMap = Services._serviceMap;
            if (SpectatorServiceType == null || IsSpectatingGetter == null || serviceMap == null)
                return false;

            if (
                !serviceMap.TryGetValue(SpectatorServiceType, out var service)
                || service == null
                || !SpectatorServiceType.IsInstanceOfType(service)
                || !IsLiveServiceObject(service)
            )
                return false;

            return ReadIsSpectatingFromService(service);
        }
        catch
        {
            return true;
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

        if (SpectatorServiceType == null || IsSpectatingGetter == null || serviceMap == null)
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
            return ReadIsSpectatingFromService(service);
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

    private static bool ReadIsSpectatingFromService(object service)
    {
        var bound = _boundSpectatingReader;
        if (bound != null && ReferenceEquals(bound.Service, service))
            return bound.Read();

        var getter = IsSpectatingGetter;
        if (getter == null)
            return false;

        Func<bool> read;
        try
        {
            read = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), service, getter);
        }
        catch
        {
            read = () => getter.Invoke(service, null) is true;
        }
        _boundSpectatingReader = new BoundSpectatingReader(service, read);
        return read();
    }

    private static Func<T>? BuildStaticPropertyReader<T>(Type? declaringType, string propertyName)
    {
        var property = declaringType?.GetProperty(
            propertyName,
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        );
        if (
            property?.GetMethod is not { IsStatic: true } getter
            || !typeof(T).IsAssignableFrom(property.PropertyType)
        )
            return null;

        if (
            property.PropertyType == typeof(T)
            || (!property.PropertyType.IsValueType && !typeof(T).IsValueType)
        )
        {
            try
            {
                return (Func<T>)Delegate.CreateDelegate(typeof(Func<T>), getter);
            }
            catch
            {
                // Fall back to reflection if a runtime rejects delegate binding.
            }
        }

        return () => (T)getter.Invoke(null, null)!;
    }

    private sealed class BoundSpectatingReader(object service, Func<bool> read)
    {
        internal readonly object Service = service;
        internal readonly Func<bool> Read = read;
    }
}
