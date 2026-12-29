#nullable enable
using Xunit;

namespace Architecture.Tests;

public sealed class KeybindSettingsMobileGuardTests
{
    private const string RefreshSupport =
        "BazaarPlusPlus.Patches.Settings.BppKeybindSettingsPatchSupport";
    private const string TouchPlatform = "BazaarPlusPlus.GameInterop.Touch.TouchPlatform";
    private const string HostPlatformKey = "BazaarPlusPlus.Host.HostPlatformKey";
    private const string IosDirectLoginConfig = "BazaarPlusPlus.Patches.Ios.IosDirectLoginConfig";

    // A mobile platform adds no key rows. Every patch that starts the key-row refresh must skip
    // itself there through Prepare, or that one patch adds the rows.
    [Fact]
    public void Every_patch_that_adds_key_rows_is_off_on_a_mobile_platform()
    {
        ArchitectureRules.Holds(
            "A patch that calls BppKeybindSettingsPatchSupport.RunRefresh needs "
                + "Prepare() => !TouchPlatform.IsMobile.",
            build =>
            {
                var patches = build
                    .TypesIn("BazaarPlusPlus.Patches.Settings")
                    .Where(type =>
                        type.FullName != RefreshSupport
                        && type.Instructions.Any(op => op.Targets(RefreshSupport, "RunRefresh"))
                    )
                    .ToArray();
                Assert.True(
                    patches.Length >= 3,
                    $"{build.Configuration}: found {patches.Length} key-row patches, expected at least 3."
                );
                return patches
                    .Where(type =>
                        !type.Methods.Any(method =>
                            method.Name == "Prepare"
                            && method.Instructions.Any(op =>
                                op.Targets(TouchPlatform, "get_IsMobile")
                            )
                        )
                    )
                    .Select(type => $"{type.FullName} has no mobile Prepare guard");
            }
        );
    }

    [Theory]
    [InlineData("AnimatedSkillIconPatch")]
    [InlineData("AnimatedSkillDetailPatch")]
    public void Animated_skill_patches_skip_mobile_in_prepare(string patch)
    {
        ArchitectureRules.Holds(
            $"{patch} must skip mobile hosts in Prepare.",
            build =>
            {
                var type = build.Type("BazaarPlusPlus.Patches." + patch);
                var prepare = Assert.Single(type.Methods, method => method.Name == "Prepare");
                Assert.Contains(
                    prepare.Instructions,
                    op => op.Targets(TouchPlatform, "get_IsMobile")
                );
                return [];
            }
        );
    }

    [Fact]
    public void Every_ios_patch_gates_on_ios_host_in_prepare()
    {
        ArchitectureRules.Holds(
            "Every iOS patch class must guard Prepare() on HostPlatformKey.IsIos "
                + "so desktop Steam and Android builds never run it.",
            build =>
            {
                var patches = build
                    .TypesIn("BazaarPlusPlus.Patches.Ios")
                    .Where(type =>
                        type.FullName != IosDirectLoginConfig
                        && !type.FullName.Contains('+', StringComparison.Ordinal)
                    )
                    .ToArray();
                Assert.True(
                    patches.Length >= 10,
                    $"{build.Configuration}: found {patches.Length} iOS patch classes, expected at least 10."
                );
                return patches
                    .Where(type =>
                        !type.Methods.Any(method =>
                            method.Name == "Prepare"
                            && method.Instructions.Any(op =>
                                op.Targets(HostPlatformKey, "get_IsIos")
                            )
                        )
                    )
                    .Select(type => $"{type.FullName} has no iOS Prepare guard");
            }
        );
    }
}
