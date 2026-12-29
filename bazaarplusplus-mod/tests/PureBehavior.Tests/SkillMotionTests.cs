using BazaarPlusPlus.Game.SkillAnimations;
using Xunit;

public sealed class SkillMotionTests
{
    [Fact]
    public void Flow_channels_restore_wrapped_deltas_and_reset_on_each_row()
    {
        using var input = new BinaryReader(
            new MemoryStream(new byte[] { 250, 10, 20, 255, 10, 255, 50, 2 })
        );
        var field = SkillMotionLibrary.ReadChannels(input, 2, 2);
        Assert.Equal(new byte[] { 250, 10, 4, 9, 20, 50, 19, 52 }, field);
    }

    [Fact]
    public void All_presets_fit_native_mask_and_flow_slots()
    {
        var library = new SkillMotionLibrary();
        Assert.Equal(895, library.Names.Count());
        foreach (var name in library.Names)
        {
            var motion = library.Load(name);
            int count = motion.Side * motion.Side;
            Assert.Equal(count * 4, motion.Mask.Length);
            Assert.Equal(count, motion.Distortion!.Plane.Length);
            Assert.Equal(128 * 128 * 3, library.Texture(motion.Distortion.Texture).Length);
            for (int i = 0; i < motion.Layers.Length; i++)
            {
                var layer = motion.Layers[i];
                Assert.Equal(128 * 128 * 3, library.Texture(layer.Texture).Length);
                Assert.InRange(layer.Mode, 0, 3);
                if (layer.Mode == 3)
                {
                    Assert.InRange(i, 0, 1);
                    Assert.Equal(2 * count, layer.Flow!.Length);
                    Assert.True(layer.Kx != 0 || layer.Dx == 0);
                    Assert.True(layer.Ky != 0 || layer.Dy == 0);
                }
            }
            for (int p = 0; p < count; p++)
            for (int i = 0; i < 4; i++)
                if (
                    motion.Mask[4 * p + i]
                    != (i < motion.Layers.Length ? motion.Layers[i].Plane[p] : 0)
                )
                    Assert.Fail(name);
        }
    }

    [Theory]
    [InlineData(128, 128)]
    [InlineData(180, 320)]
    [InlineData(512, 512)]
    public void Distortion_only_replaces_alpha_at_source_resolution(int width, int height)
    {
        var library = new SkillMotionLibrary();
        var motion = library
            .Names.Select(library.Load)
            .First(m => m.Distortion!.Strength > 0 && m.Distortion.Centered);
        var art = new byte[width * height * 4];
        new Random(123).NextBytes(art);
        var original = art.ToArray();
        motion.SetDistortionAlpha(art, width, height);
        Assert.False(art.SequenceEqual(original));
        Assert.Equal(motion.Distortion!.Plane[0], art[3]);
        Assert.Equal(motion.Distortion.Plane[^1], art[^1]);
        for (int i = 3; i < art.Length; i += 4)
            original[i] = art[i];
        Assert.Equal(original, art);
    }

    [Theory]
    [InlineData("Icon_Skill_StrongArm", 4, 0.1488f)]
    [InlineData("Icon_Skill_StopThat", 2, 0.1488f)]
    [InlineData("Icon_Skill_Strenght", 2, 0.1f)]
    public void Retimed_layers_keep_their_sweep_speed(string name, int slot, float speed)
    {
        var layer = new SkillMotionLibrary().Load(name).Layers[slot - 1];
        Assert.Equal(speed, layer.Dx, 5);
    }

    [Fact]
    public void Unknown_icons_get_one_moving_layer_without_readback()
    {
        var motion = new SkillMotionLibrary().Load("Icon_Skill_Unreleased");
        Assert.Null(motion.Distortion);
        Assert.NotEqual(0f, Assert.Single(motion.Layers).Dx);
        Assert.Equal(255, motion.Mask[0]);
    }

    [Fact]
    public void Gpu_mask_probe_requires_unmodified_rgb_and_correctly_oriented_alpha()
    {
        byte[] rgb = [30, 48, 167, 255, 230, 0, 45, 255];
        byte[] alpha = [0, 191];
        Assert.True(
            SkillMotion.MatchesDistortionProbe([31, 48, 167, 0, 230, 0, 45, 192], rgb, alpha)
        );
        Assert.False(SkillMotion.MatchesDistortionProbe(rgb, rgb, alpha));
        Assert.False(
            SkillMotion.MatchesDistortionProbe([30, 48, 167, 191, 230, 0, 45, 0], rgb, alpha)
        );
        Assert.False(SkillMotion.MatchesDistortionProbe([0, 0, 0, 0, 230, 0, 45, 191], rgb, alpha));
        Assert.False(SkillMotion.MatchesDistortionProbe([], rgb, alpha));
    }
}
