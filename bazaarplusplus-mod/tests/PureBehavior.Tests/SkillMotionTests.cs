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

    [Theory]
    [InlineData("Icon_Skill_JUL_HotMeal", true, 512, 512)]
    [InlineData("Icon_Skill_GetBackinThere!", true, 128, 128)]
    [InlineData("Icon_Skill_JUL_Morning Rush", true, 256, 256)]
    [InlineData("Icon_Skill_JUL_HotMeal", true, 180, 320)]
    [InlineData("Icon_Skill_Unreleased", false, 320, 180)]
    public void Icons_move_without_replacing_alpha_or_mutating_the_source(
        string name,
        bool custom,
        int width,
        int height
    )
    {
        var art = new byte[width * height * 4];
        new Random(123).NextBytes(art);
        var original = art.ToArray();
        var motion = new SkillMotionLibrary().Load(name, art, width, height);
        Assert.Equal(width, motion.Width);
        Assert.Equal(height, motion.Height);
        Assert.Equal(art.Length, motion.Frame.Length);
        var highlight = new SkillMotion(art, width, height);
        motion.Render(0.13f);
        highlight.Render(0.13f);
        var first = motion.Frame.ToArray();
        Assert.Equal(custom, !first.SequenceEqual(highlight.Frame));
        motion.Render(1.7f);
        Assert.False(first.SequenceEqual(motion.Frame));
        Assert.Equal(original, art);
        for (int i = 3; i < art.Length; i += 4)
            Assert.Equal(art[i], motion.Frame[i]);
        motion.Render(0.13f);
        Assert.Equal(first, motion.Frame);
    }
}
