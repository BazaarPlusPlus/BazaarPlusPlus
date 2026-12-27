namespace BazaarPlusPlus.Game.FullRunReplay;

// Host patches consult this before recording frames, capturing combat or issuing live commands.
public static class FullRunReplayGuard
{
    private static Lease? active;
    public static string? ActiveRunId => Volatile.Read(ref active)?.RunId;
    public static bool IsActive => ActiveRunId != null;

    // Only a forward step dispatches native events. Seeking folds even the destination frame.
    public static FullRunReplayStep? LiveStep { get; internal set; }

    public static IDisposable Begin(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId))
            throw new ArgumentException("Run ID is required.", nameof(runId));
        var lease = new Lease(runId);
        if (Interlocked.CompareExchange(ref active, lease, null) != null)
            throw new InvalidOperationException("A full run replay is already active.");
        return lease;
    }

    private sealed class Lease(string runId) : IDisposable
    {
        internal string RunId { get; } = runId;

        public void Dispose() => Interlocked.CompareExchange(ref active, null, this);
    }
}
