namespace ClassIsland.ExamReminder.Models;

// Local task state is separate from the frequently replaced exam sync status.
public sealed record PluginUpdateState
{
    public string CommandId { get; init; } = "";
    public string TargetVersion { get; init; } = "";
    public string Status { get; init; } = "pending";
    public string UpdateMode { get; init; } = "manual";
    public bool AutoSubmitAttempted { get; init; }
    public bool PackageReady { get; init; }
    public string CacheId { get; init; } = "";
    public PluginUpdatePackage? Package { get; init; }
    public PluginManagementCommand? DownloadCommand { get; init; }
    public DateTimeOffset? ResumeAfter { get; init; }
    public string Error { get; init; } = "";
    public DateTimeOffset? UpdatedAt { get; init; }
}

// Immutable release identity; cache names are random local IDs, never server-supplied paths.
public sealed record PluginUpdatePackage(string ReleaseId, int Bytes, int PartsTotal, string Sha256)
{
    public const int PartBytes = 512 * 1024;

    public static PluginUpdatePackage FromCommand(PluginManagementCommand command)
    {
        var payload = command.Payload;
        if (!payload.TryGetValue("releaseId", out var release) || release.ValueKind != System.Text.Json.JsonValueKind.String ||
            string.IsNullOrWhiteSpace(release.GetString()) ||
            !payload.TryGetValue("bytes", out var bytes) || !bytes.TryGetInt32(out var size) || size < 22 || size > 20 * 1024 * 1024 ||
            !payload.TryGetValue("partsTotal", out var parts) || !parts.TryGetInt32(out var total) || total != (size + PartBytes - 1) / PartBytes ||
            !payload.TryGetValue("sha256", out var hash) || hash.ValueKind != System.Text.Json.JsonValueKind.String ||
            hash.GetString() is not { Length: 64 } checksum || !checksum.All(Uri.IsHexDigit))
            throw new InvalidDataException("学校下发的插件包信息无效");
        return new(release.GetString()!, size, total, checksum.ToUpperInvariant());
    }
}
