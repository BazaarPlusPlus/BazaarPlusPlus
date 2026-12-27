#pragma warning disable CS0436
#nullable enable
using System.Reflection;
using System.Runtime.CompilerServices;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;

namespace BazaarPlusPlus.Host.Ios.Audio;

internal static class IosVoBankLruTuner
{
    internal const int DesktopVoBankCacheCapacity = 8;
    internal const int IosVoBankCacheCapacity = 3;

    private static readonly BppLogEvent VoLruTunedEvent = new(
        BppLogFeatureScope.Touch,
        "touch.fmod_bank.vo_lru_tuned"
    );

    private static readonly FieldInfo? VoBankLruField = typeof(SoundManager).GetField(
        "_voBankLru",
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
    );

    private static readonly ConditionalWeakTable<SoundManager, object> Tuned = new();

    internal static void TuneVoBankLru(SoundManager? manager)
    {
        if (manager == null || VoBankLruField == null)
            return;

        lock (Tuned)
        {
            if (Tuned.TryGetValue(manager, out _))
                return;
            Tuned.Add(manager, new object());
        }

        try
        {
            if (VoBankLruField.GetValue(manager) is VOBankLru existing && existing.Count > 0)
                return;

            VoBankLruField.SetValue(manager, new VOBankLru(IosVoBankCacheCapacity));
            BppLog.InfoEvent(
                VoLruTunedEvent,
                ("previous_capacity", DesktopVoBankCacheCapacity),
                ("ios_capacity", IosVoBankCacheCapacity)
            );
        }
        catch (Exception ex)
        {
            BppLog.WarnEvent(VoLruTunedEvent, ex, ("stage", "tune_vo_lru"));
        }
    }
}
