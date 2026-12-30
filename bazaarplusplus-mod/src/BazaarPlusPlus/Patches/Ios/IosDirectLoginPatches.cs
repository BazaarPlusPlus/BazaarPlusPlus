#pragma warning disable CS0436
#nullable enable
using Bazaar;
using BazaarPlusPlus.Host;
using HarmonyLib;
using Managers;
using Managers.Login;
using TheBazaar;
using TheBazaar.AppFramework;
using TheBazaar.Auth;
using TheBazaar.Steam;
using UnityEngine;

namespace BazaarPlusPlus.Patches.Ios;

/// <summary>
/// No-Steam Direct Tempo Login configuration for the iOS Mono host. Every patch below gates on
/// <see cref="HostPlatformKey.IsIos"/> in <c>[HarmonyPrepare]</c>, so desktop Steam and Android
/// builds never apply or invoke them.
/// </summary>
internal static class IosDirectLoginConfig
{
    /// <summary>
    /// Client platform sent to <c>api.playthebazaar.com</c> with <see cref="Storefront.Direct"/>.
    /// Live API verification against 1.0.13639 confirmed <c>("ios", "direct")</c> returns
    /// <c>unsupported</c> (<c>InitBlocked</c>), while <c>("macos", "direct")</c> returns
    /// <c>supported</c>. <see cref="Application.platform"/> remains <see cref="RuntimePlatform.IPhonePlayer"/>
    /// so the game keeps its mobile HUD and touch layouts.
    /// </summary>
    internal static ClientPlatform SdkClientPlatform { get; set; } = ClientPlatform.Macos;
}

/// <summary>
/// Skips <see cref="SteamModule.InitializePlatform"/> on iOS so absent Steam binaries / client
/// never trigger <c>DllNotFoundException</c>, the "Failed to connect with Steam" modal, or
/// <see cref="Application.Quit()"/>. Leaves <see cref="SteamModule.Initialized"/> false so all
/// downstream Steam callers short-circuit cleanly.
/// </summary>
[HarmonyPatch(typeof(SteamModule), nameof(SteamModule.InitializePlatform))]
internal static class IosSkipSteamInitializePlatformPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static bool Prefix(ref Task __result)
    {
        __result = Task.CompletedTask;
        return false;
    }
}

/// <summary>Guards <see cref="SteamModule.Initialize"/> on iOS if called directly.</summary>
[HarmonyPatch(typeof(SteamModule), nameof(SteamModule.Initialize))]
internal static class IosSkipSteamInitializePatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static bool Prefix(ref Task __result)
    {
        __result = Task.CompletedTask;
        return false;
    }
}

/// <summary>Switches SDK storefront from <see cref="Storefront.Steam"/> to <see cref="Storefront.Direct"/> on iOS.</summary>
[HarmonyPatch(typeof(Config), nameof(Config.GetSdkStorefront))]
internal static class IosDirectStorefrontPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static bool Prefix(ref Storefront __result)
    {
        __result = Storefront.Direct;
        return false;
    }
}

/// <summary>
/// Spoofs <see cref="ClientPlatforms.Current"/> to <see cref="ClientPlatform.Macos"/> (configurable
/// via <see cref="IosDirectLoginConfig.SdkClientPlatform"/>) so <see cref="BazaarSdk"/> reports
/// <c>("macos", "direct", version)</c> without altering <see cref="Application.platform"/>.
/// </summary>
[HarmonyPatch(typeof(ClientPlatforms), nameof(ClientPlatforms.Current))]
internal static class IosClientPlatformOverridePatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static bool Prefix(ref ClientPlatform __result)
    {
        __result = IosDirectLoginConfig.SdkClientPlatform;
        return false;
    }
}

/// <summary>Marks crash metadata <c>is_steam</c> as false on iOS.</summary>
[HarmonyPatch(typeof(AppLoader), "IsSteamBuild")]
internal static class IosNotSteamBuildPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static bool Prefix(ref bool __result)
    {
        __result = false;
        return false;
    }
}

/// <summary>
/// Replaces Steam auto-login with Direct Tempo session launch: resumes any saved refresh-token
/// session or transitions cleanly to <see cref="ELoginState.Landing"/>.
/// </summary>
[HarmonyPatch(typeof(TryAutoLoginState), "Launch", typeof(CancellationToken))]
internal static class IosDirectAutoLoginPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static bool Prefix(
        TryAutoLoginState __instance,
        CancellationToken ct,
        ref Task __result
    )
    {
        __result = LaunchDirectAsync(__instance, ct);
        return false;
    }

    private static async Task LaunchDirectAsync(TryAutoLoginState state, CancellationToken ct)
    {
        while (true)
        {
            var result = await state._session.Launch(ct);
            if (await state.Apply(result, state._session.IsBanned, ct))
                break;
        }
    }
}

/// <summary>
/// Configures <see cref="LoginManager"/> states for Direct Tempo login on iOS: constructs
/// <see cref="LandingState"/> with <c>steam: false</c> and <see cref="LoginState"/> with
/// <c>linkSteam: null</c> so Tempo email+password login works directly without forcing Steam linking.
/// </summary>
[HarmonyPatch(typeof(LoginManager), "SetupStates", typeof(CancellationToken))]
internal static class IosDirectLoginStatesPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    private static void Postfix(
        LoginManager __instance,
        CancellationToken ct,
        Dictionary<ELoginState, ILoginState> __result
    )
    {
        if (__result == null)
            return;
        var session = Services.Get<AccountSessionCoordinator>();
        var directLogin = new LoginState(
            __instance.loginStateView,
            session,
            __instance,
            ct,
            linkSteam: null
        );
        __instance._loginState = directLogin;
        __result[ELoginState.LogIn] = directLogin;
        __result[ELoginState.Landing] = new LandingState(__instance.landingStateView, steam: false);
    }
}

/// <summary>
/// Defensive guard for <see cref="AccountOptionsState"/> if the macOS Steam build's scene omits
/// <c>loginOptionsView</c> or <c>createOptionsView</c>: bypasses directly to the email state
/// (or back to <see cref="ELoginState.Landing"/> when returning from it) without throwing.
/// </summary>
[HarmonyPatch(typeof(AccountOptionsState))]
internal static class IosAccountOptionsFallbackPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    [HarmonyPatch(nameof(AccountOptionsState.OnEnter))]
    private static bool OnEnterPrefix(AccountOptionsState __instance)
    {
        if (__instance._view != null)
            return true;
        var machine = __instance._login?.StateMachine;
        if (machine != null)
            machine.GoToNextState(Next(machine.PreviousState, __instance._emailState));
        return false;
    }

    internal static ELoginState Next(ELoginState previous, ELoginState email) =>
        previous == email ? ELoginState.Landing : email;

    [HarmonyPrefix]
    [HarmonyPatch(nameof(AccountOptionsState.OnExit))]
    private static bool OnExitPrefix(AccountOptionsState __instance)
    {
        return Exit(__instance._view != null, action => __instance._login?.SetBackAction(action));
    }

    internal static bool Exit(bool hasView, Action<Action?> setBackAction)
    {
        if (hasView)
            return true;
        setBackAction(null);
        return false;
    }
}

/// <summary>
/// Marks the sideloaded iOS Mono app as sideloaded so <see cref="AccountSessionCoordinator.UsesNativeStore"/>
/// and <see cref="AccountSessionCoordinator.UsesNativeLogin"/> return false instead of attempting
/// unavailable StoreKit IAP or Game Center flows.
/// </summary>
[HarmonyPatch(
    typeof(AccountSessionCoordinator),
    nameof(AccountSessionCoordinator.IsSideload),
    MethodType.Getter
)]
internal static class IosSideloadAccountSessionPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static bool Prefix(ref bool __result)
    {
        __result = true;
        return false;
    }
}
