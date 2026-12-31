namespace ClassIsland.ExamReminder.Models;

// Local task state is separate from the frequently replaced exam sync status.
public sealed record PluginUpdateState
{
    public string CommandId { get; init; } = "";
    public string TargetVersion { get; init; } = "";
    public string Status { get; init; } = "pending";
    public bool PackageReady { get; init; }
    public string Error { get; init; } = "";
    public DateTimeOffset? UpdatedAt { get; init; }
}
