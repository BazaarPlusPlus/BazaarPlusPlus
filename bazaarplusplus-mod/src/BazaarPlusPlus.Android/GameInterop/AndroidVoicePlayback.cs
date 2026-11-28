using BazaarPlusPlus.Game.VoiceSubtitles;
using Il2Cpp;
using Il2CppFMOD;
using Il2CppFMOD.Studio;
using Il2CppTheBazaar.AppFramework;

namespace BazaarPlusPlus.Android.GameInterop;

internal static class AndroidVoicePlayback
{
    public static VoiceLine Read()
    {
        Services.TryGet<SoundManager>(out var manager);
        var player = manager == null ? null : manager.VOPlayer;
        if (player == null)
            return default;

        return Read(player.TutorialVOEvent) is { Stem: not null } tutorial
            ? tutorial
            : Read(player.DialogueVOEvent);
    }

    private static VoiceLine Read(EventInstance instance)
    {
        if (!instance.hasHandle() || instance.getChannelGroup(out var group) != RESULT.OK)
            return default;
        VoiceLine found = default;
        return Scan(group, ref found) ? found : default;
    }

    // A Studio event's master group may contain only child tracks.
    private static bool Scan(ChannelGroup group, ref VoiceLine found)
    {
        if (group.getNumChannels(out var channels) != RESULT.OK)
            return false;
        for (var i = 0; i < channels; i++)
        {
            if (
                group.getChannel(i, out var channel) != RESULT.OK
                || channel.getCurrentSound(out var sound) != RESULT.OK
                || sound.getName(out var name, 512) != RESULT.OK
                || string.IsNullOrEmpty(name)
                || !VoiceLineCatalog.TryResolveSound(name, out var line)
            )
                continue;
            if (found.Stem != null && found.Stem != line.Stem)
                return false;
            found = line;
        }
        if (group.getNumGroups(out var groups) != RESULT.OK)
            return false;
        for (var i = 0; i < groups; i++)
        {
            if (group.getGroup(i, out var child) != RESULT.OK || !Scan(child, ref found))
                return false;
        }
        return true;
    }
}
