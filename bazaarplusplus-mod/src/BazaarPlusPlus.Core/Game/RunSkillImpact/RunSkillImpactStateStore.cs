using System.Security.Cryptography;
using System.Text;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Storage.Paths;
using Newtonsoft.Json;

namespace BazaarPlusPlus.Game.RunSkillImpact;

public sealed class RunSkillImpactStateStore(string stateDirectory)
{
    public static RunSkillImpactStateStore FromDataRoot(string dataRoot) =>
        new(PathConstants.RunSkillImpact(dataRoot));

    private string FileName(string id)
    {
        using var sha = SHA256.Create();
        var key = BitConverter
            .ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(id)))
            .Replace("-", "");
        return Path.Combine(stateDirectory, $"run-{key}.json");
    }

    public bool TryLoad(string runId, out RunSkillImpactPersistedState? state)
    {
        var path = FileName(runId);
        state = File.Exists(path)
            ? JsonConvert.DeserializeObject<RunSkillImpactPersistedState>(File.ReadAllText(path))
            : null;
        return state != null;
    }

    public void Save(string runId, RunSkillImpactPersistedState state) =>
        AtomicFileWriter.Write(
            FileName(runId),
            Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(state))
        );

    public void Delete(string runId)
    {
        var path = FileName(runId);
        if (File.Exists(path))
            File.Delete(path);
    }

    public void PruneExcept(string? activeRunId)
    {
        if (!Directory.Exists(stateDirectory))
            return;
        var keep = activeRunId == null ? null : FileName(activeRunId);
        foreach (var path in Directory.EnumerateFiles(stateDirectory, "run-*.json"))
            if (path != keep)
                File.Delete(path);
    }
}
