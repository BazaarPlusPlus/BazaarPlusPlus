#nullable enable

using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;

namespace BazaarPlusPlus.Game.NameOverride;

public enum NameOverrideOperation
{
    ResolveProfile,
    DisplayUsername,
    UpdatePlayer,
    SetHeroName,
}

internal enum NameOverrideReasonCode
{
    ProfileUnavailable,
    Replaced,
}

public static class NameOverrideLog
{
    public static void ProfileUnavailable() =>
        BppLog.DebugEvent(
            new BppLogEvent(BppLogFeatureScope.NameOverride, "name_override.value.skipped"),
            () =>
                [
                    ("operation", NameOverrideOperation.ResolveProfile),
                    ("reason_code", NameOverrideReasonCode.ProfileUnavailable),
                ]
        );

    public static void Applied(NameOverrideOperation operation) =>
        BppLog.DebugEvent(
            new BppLogEvent(BppLogFeatureScope.NameOverride, "name_override.value.applied"),
            () => [("operation", operation), ("reason_code", NameOverrideReasonCode.Replaced)]
        );
}
