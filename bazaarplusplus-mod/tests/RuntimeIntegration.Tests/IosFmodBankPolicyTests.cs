#nullable enable
using System.Reflection;
using BazaarPlusPlus.Host.Ios.Audio;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class IosFmodBankPolicyTests : IosPatchTestBase
{
    [Fact]
    public void Ios_vo_bank_lru_capacity_evicts_inactive_banks_while_protecting_in_use_vo()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var lruType = runtime.GetType("VOBankLru", throwOnError: true)!;
        var manager = UnityFixture.Create<SoundManager>();
        var field = HarmonyLib.AccessTools.Field(typeof(SoundManager), "_voBankLru");
        var capacity = HarmonyLib.AccessTools.Field(lruType, "_capacity");
        var desktop = Activator.CreateInstance(
            lruType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            [8],
            null
        )!;
        field.SetValue(manager, desktop);
        Assert.Equal(8, capacity.GetValue(desktop));
        IosVoBankLruTuner.TuneVoBankLru(manager);
        var lru = field.GetValue(manager)!;
        Assert.Equal(3, capacity.GetValue(lru));
        IosVoBankLruTuner.TuneVoBankLru(manager);
        Assert.Same(lru, field.GetValue(manager));
        var touch = lruType.GetMethod("Touch", BindingFlags.Instance | BindingFlags.Public)!;
        var takeEvictions = lruType.GetMethod(
            "TakeEvictions",
            BindingFlags.Instance | BindingFlags.Public
        )!;
        var contains = lruType.GetMethod("Contains", BindingFlags.Instance | BindingFlags.Public)!;
        var countProp = lruType.GetProperty("Count", BindingFlags.Instance | BindingFlags.Public)!;

        var busy = UnityFixture.Create<SoundManager>();
        touch.Invoke(desktop, ["busy"]);
        field.SetValue(busy, desktop);
        IosVoBankLruTuner.TuneVoBankLru(busy);
        Assert.Same(desktop, field.GetValue(busy));
        Assert.True((bool)contains.Invoke(desktop, ["busy"])!);
        touch.Invoke(lru, ["VO_Heroes_Vanessa"]); // Player hero (always in use)
        touch.Invoke(lru, ["VO_Heroes_Pyg"]); // Old opponent 1
        touch.Invoke(lru, ["VO_Heroes_Mak"]); // Old opponent 2
        touch.Invoke(lru, ["VO_Heroes_Karnok"]); // Active opponent (in use)

        Predicate<string> inUse = name => name is "VO_Heroes_Vanessa" or "VO_Heroes_Karnok";
        var evicted = (List<string>)takeEvictions.Invoke(lru, [inUse])!;
        Assert.Equal(["VO_Heroes_Pyg"], evicted);
        Assert.Equal(IosVoBankLruTuner.IosVoBankCacheCapacity, (int)countProp.GetValue(lru)!);
        Assert.True((bool)contains.Invoke(lru, ["VO_Heroes_Vanessa"])!);
        Assert.True((bool)contains.Invoke(lru, ["VO_Heroes_Karnok"])!);
    }
}
