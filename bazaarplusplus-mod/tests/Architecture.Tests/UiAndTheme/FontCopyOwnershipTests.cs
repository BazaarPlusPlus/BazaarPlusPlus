using Xunit;

namespace Architecture.Tests;

public sealed class FontCopyOwnershipTests
{
    // Destroying an instantiated font also destroys its shared material and atlas textures.
    [Fact]
    public void A_font_copy_lets_go_of_the_shared_material_and_atlas_before_it_is_destroyed()
    {
        foreach (var build in CompiledArtifacts.Builds)
        {
            var typography = build.Type("BazaarPlusPlus.GameInterop.Fonts.NativeGameTypography");
            var body = typography
                .Methods.Single(m => m.Name == "DestroyCopy")
                .Instructions.ToList();
            var destroy = body.FindIndex(op =>
                op.Targets("UnityEngine.Object", "DestroyImmediate")
                || op.Targets("UnityEngine.Object", "Destroy")
            );
            foreach (
                var (owner, setter) in new[]
                {
                    ("TMPro.TMP_Asset", "set_material"),
                    ("TMPro.TMP_FontAsset", "set_atlasTextures"),
                }
            )
            {
                var index = body.FindIndex(op => op.Targets(owner, setter));
                Assert.InRange(index, 1, destroy - 1);
                Assert.Equal("ldnull", body[index - 1].OpCode);
            }
        }
    }
}
