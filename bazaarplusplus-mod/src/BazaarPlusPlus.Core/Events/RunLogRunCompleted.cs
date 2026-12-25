#nullable enable
namespace BazaarPlusPlus.Core.Events;

// Published after commit, on the ordered writer for queued stores. Handlers must
// return promptly and must not wait on that same queue.
public sealed class RunLogRunCompleted
{
    public string RunId { get; set; } = string.Empty;
}
