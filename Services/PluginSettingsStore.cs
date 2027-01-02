using System.Text.Json;
using ClassIsland.ExamReminder.Models;

namespace ClassIsland.ExamReminder.Services;

public sealed class PluginSettingsStore
{
    private readonly object _gate = new();
    private readonly string _folder;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    public PluginSettings Settings { get; private set; }
    public string? SaveError { get; private set; }
    public event EventHandler? Changed;

    public PluginSettingsStore(Plugin plugin) : this(plugin.PluginConfigFolder) { }
    public PluginSettingsStore(string folder)
    {
        _folder = folder;
        try { Settings = Read<PluginSettings>("Settings.json") ?? new(); }
        catch (Exception ex) { Settings = new(); SaveError = $"配置读取失败：{ex.Message}"; }
        Normalize(Settings);
    }

    public bool IsManagedLocked(string id) { lock (_gate) return Settings.ManagedLockedSettings.Contains(id, StringComparer.Ordinal); }

    public PluginSettings Snapshot()
    {
        lock (_gate) return JsonSerializer.Deserialize<PluginSettings>(JsonSerializer.Serialize(Settings, JsonOptions), JsonOptions)!;
    }

    public void Update(Action<PluginSettings> update)
    {
        lock (_gate)
        {
            var candidate = Snapshot();
            update(candidate);
            if (candidate.BaseUrl != Settings.BaseUrl || candidate.ServiceMode != Settings.ServiceMode || candidate.PluginInstanceId != Settings.PluginInstanceId)
            {
                foreach (var (id, original) in Settings.ManagedLocalSettings) ManagedSettingsSchema.Set(candidate, id, original);
                candidate.ManagedLocalSettings = []; candidate.ManagedLockedSettings = []; candidate.ManagedSettingsRevision = 0; candidate.PendingUpdateVersion = ""; candidate.SchoolUpdate = null;
            }
            else
            {
                foreach (var id in Settings.ManagedLockedSettings)
                    ManagedSettingsSchema.Property(id).SetValue(candidate, ManagedSettingsSchema.Property(id).GetValue(Settings));
                // Keep the latest unlocked local choice for a later release from management.
                var oldValues = ManagedSettingsSchema.Snapshot(Settings);
                foreach (var id in Settings.ManagedLocalSettings.Keys)
                    if (!Settings.ManagedLockedSettings.Contains(id) && JsonSerializer.Serialize(ManagedSettingsSchema.Property(id).GetValue(candidate)) != oldValues[id].GetRawText())
                        candidate.ManagedLocalSettings[id] = JsonSerializer.SerializeToElement(ManagedSettingsSchema.Property(id).GetValue(candidate));
            }
            if ((Settings.IsPaired && !candidate.IsPaired) || candidate.ClientSecret != Settings.ClientSecret)
            {
                candidate.SchoolUpdate = null;
                candidate.PendingUpdateVersion = "";
            }
            Normalize(candidate);
            Commit(candidate);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyManaged(long revision, IReadOnlyDictionary<string, JsonElement> values, IReadOnlyList<string> locks)
    {
        lock (_gate)
        {
            if (revision <= Settings.ManagedSettingsRevision) return;
            ManagedSettingsSchema.Validate(values);
            if (locks.Any(id => !values.ContainsKey(id))) throw new ArgumentException("学校锁定字段必须有对应设置值");
            var candidate = Snapshot();
            foreach (var (id, original) in candidate.ManagedLocalSettings.ToArray())
                if (!values.ContainsKey(id)) { ManagedSettingsSchema.Set(candidate, id, original); candidate.ManagedLocalSettings.Remove(id); }
            var originals = ManagedSettingsSchema.Snapshot(candidate);
            foreach (var (id, value) in values)
            {
                candidate.ManagedLocalSettings.TryAdd(id, originals[id]);
                ManagedSettingsSchema.Set(candidate, id, value);
            }
            if (!values.ContainsKey("reminderMinutes") && (values.ContainsKey("enableFifteenMinuteReminder") || values.ContainsKey("enableFiveMinuteReminder")))
            {
                candidate.ReminderMinutes = (candidate.ReminderMinutes ?? []).Where(n => n != 15 && n != 5).ToList();
                if (candidate.EnableFifteenMinuteReminder) candidate.ReminderMinutes.Add(15);
                if (candidate.EnableFiveMinuteReminder) candidate.ReminderMinutes.Add(5);
            }
            candidate.ManagedSettingsRevision = revision;
            candidate.ManagedLockedSettings = locks.Distinct(StringComparer.Ordinal).ToList();
            Normalize(candidate);
            if (!Commit(candidate)) throw new IOException(SaveError);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool Commit(PluginSettings candidate)
    {
        var json = JsonSerializer.Serialize(candidate, JsonOptions);
        if (json == JsonSerializer.Serialize(Settings, JsonOptions)) return true;
        try { WriteAtomic("Settings.json", json); SaveError = null; }
        catch (Exception ex) { SaveError = $"设置未保存：{ex.Message}"; return false; }
        Settings = candidate;
        return true;
    }

    public bool IsCurrentSchoolOwner(PluginSettings owner)
    {
        lock (_gate) return Settings.ServiceMode == "school" && Settings.IsPaired && Settings.BaseUrl == owner.BaseUrl &&
            Settings.PluginInstanceId == owner.PluginInstanceId && Settings.ClientSecret == owner.ClientSecret;
    }

    public string UpdateDownloadFolder(string cacheId)
    {
        if (!Guid.TryParseExact(cacheId, "N", out _)) throw new InvalidDataException("本地下载标识无效");
        return Path.Combine(_folder, "Updates", "Downloads", cacheId);
    }

    public void ClearCompletedDownload(PluginUpdateState update)
    {
        if (update.Package is null) return;
        var folder = UpdateDownloadFolder(update.CacheId);
        for (var part = 0; part < update.Package.PartsTotal; part++)
        {
            File.Delete(Path.Combine(folder, $"{part:D3}.part"));
            File.Delete(Path.Combine(folder, $"{part:D3}.part.tmp"));
        }
        File.Delete(Path.Combine(folder, "Complete.tmp"));
        Directory.Delete(folder); // Only our known files; never recursively remove a directory.
    }

    // The queue operation and connection/task check share the settings lock.
    public void SubmitSchoolUpdate(PluginSettings owner, PluginUpdateState expected, Action submit)
    {
        lock (_gate)
        {
            if (!IsCurrentSchoolOwner(owner) || Settings.SchoolUpdate is not {} current ||
                current.CommandId != expected.CommandId || current.TargetVersion != expected.TargetVersion || current.CacheId != expected.CacheId ||
                current.Package != expected.Package || current.UpdateMode != expected.UpdateMode || !current.PackageReady || current.Status != "manual_required" || !expected.PackageReady || expected.Status != "manual_required")
                throw new InvalidOperationException("连接或更新任务已变化，请重新检查更新任务。");
            submit();
            var candidate = Snapshot();
            candidate.SchoolUpdate = expected with { Status = "queued", UpdatedAt = DateTimeOffset.Now, Error = "" };
            if (!Commit(candidate)) throw new IOException("安装包已提交宿主，但更新状态未保存：" + SaveError);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public string StagedUpdatePath => Path.Combine(_folder, "Updates", "SchoolUpdate.cipx");

    public string StageUpdatePackage(byte[] bytes)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StagedUpdatePath)!);
            var temporary = StagedUpdatePath + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, StagedUpdatePath, true);
            return StagedUpdatePath;
        }
    }

    public bool SaveSchoolUpdate(PluginSettings owner, PluginUpdateState update, byte[]? package = null, string? packagePath = null)
    {
        lock (_gate)
        {
            // A completed request from a former school/identity must not replace a new task or package.
            if (!IsCurrentSchoolOwner(owner)) return false;
            if (package is not null) StageUpdatePackage(package);
            if (packagePath is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StagedUpdatePath)!);
                File.Move(packagePath, StagedUpdatePath, true);
            }
            var candidate = Snapshot();
            candidate.SchoolUpdate = update with { UpdatedAt = DateTimeOffset.Now };
            candidate.PendingUpdateVersion = update.Status is "installed" or "cancelled" or "expired" ? "" : update.TargetVersion;
            if (!Commit(candidate)) throw new IOException(SaveError);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool HasCompletedAction(string key)
    {
        lock (_gate) return Settings.CompletedActions.Contains(key, StringComparer.Ordinal);
    }

    public void MarkCompletedAction(string key) => Update(settings =>
    {
        if (!settings.CompletedActions.Contains(key, StringComparer.Ordinal)) settings.CompletedActions.Add(key);
        if (settings.CompletedActions.Count > 2000) settings.CompletedActions.RemoveRange(0, settings.CompletedActions.Count - 2000);
    });

    public T? Read<T>(string name)
    {
        lock (_gate)
        {
            var path = Path.Combine(_folder, name);
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions) : default;
        }
    }

    public void Write<T>(string name, T value)
    {
        lock (_gate) WriteAtomic(name, JsonSerializer.Serialize(value, JsonOptions));
    }

    public void Delete(string name)
    {
        lock (_gate)
        {
            var path = Path.Combine(_folder, name);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private void WriteAtomic(string name, string json)
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, name);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, json);
        File.Move(temporary, path, true);
    }

    public static void Normalize(PluginSettings value)
    {
        if (value.ServiceMode is not ("school" or "online")) value.ServiceMode = "school";
        if (string.IsNullOrWhiteSpace(value.PluginInstanceId)) value.PluginInstanceId = $"classisland-{Guid.NewGuid():N}";
        if (string.IsNullOrWhiteSpace(value.ClientSecret) || value.ClientSecret.Length < 32) value.ClientSecret = PluginSettings.CreateSecret();
        value.IdentitySchemaVersion = Math.Clamp(value.IdentitySchemaVersion, 1, PluginSettings.CurrentIdentitySchemaVersion);
        value.IdentityStatus = string.IsNullOrWhiteSpace(value.IdentityStatus) ? "active" : value.IdentityStatus;
        value.BrowserLeadMinutes = Math.Clamp(value.BrowserLeadMinutes, 1, 240);
        value.SyncSeconds = Math.Clamp(value.SyncSeconds, 30, 3600);
        value.FullSyncMinutes = Math.Clamp(value.FullSyncMinutes, 1, 1440);
        value.RequestTimeoutSeconds = Math.Clamp(value.RequestTimeoutSeconds, 3, 60);
        value.MaxRetryMinutes = Math.Clamp(value.MaxRetryMinutes, 1, 120);
        value.CacheMaxHours = Math.Clamp(value.CacheMaxHours, 1, 168);
        value.ReminderMinutes ??= new[] { value.EnableFifteenMinuteReminder ? 15 : 0, value.EnableFiveMinuteReminder ? 5 : 0 }
            .Where(x => x > 0).ToList();
        value.ReminderMinutes = value.ReminderMinutes.Where(x => x is > 0 and <= 1440).Distinct().OrderDescending().Take(20).ToList();
        value.EndReminderMinutes ??= [15, 5];
        value.EndReminderMinutes = value.EndReminderMinutes.Where(x => x is > 0 and <= 1440).Distinct().OrderDescending().Take(20).ToList();
        value.ReminderDurationSeconds = Math.Clamp(value.ReminderDurationSeconds, 3, 120);
        value.ReminderGraceSeconds = Math.Clamp(value.ReminderGraceSeconds, 0, 600);
        value.ExamModeLeadMinutes = Math.Clamp(value.ExamModeLeadMinutes, 0, 240);
        value.ExamModeTailMinutes = Math.Clamp(value.ExamModeTailMinutes, 0, 240);
        value.SessionBoundaryHour = Math.Clamp(value.SessionBoundaryHour, 1, 23);
        value.SchoolTimeZone = string.IsNullOrWhiteSpace(value.SchoolTimeZone) ? "Asia/Shanghai" : value.SchoolTimeZone;
        value.SuppressedProviders ??= [];
        value.CompletedActions ??= [];
        value.ManagedLocalSettings ??= [];
        value.ManagedLockedSettings ??= [];
        value.ReadAnnouncements ??= [];
        value.OfflineChecksBeforeReopen = Math.Clamp(value.OfflineChecksBeforeReopen, 1, 10);
        value.BrowserCooldownSeconds = Math.Clamp(value.BrowserCooldownSeconds, 30, 3600);
        value.MaxBrowserCooldownMinutes = Math.Clamp(value.MaxBrowserCooldownMinutes, 1, 120);
        value.AnnouncementRefreshMinutes = Math.Clamp(value.AnnouncementRefreshMinutes, 5, 1440);
        value.ReminderTemplate ??= "距离{考试}开始还有{分钟}分钟。";
        value.StartTemplate ??= "{考试}现在开始。";
        value.EndTemplate ??= "距离{考试}结束还有{分钟}分钟，请检查答题卡。";
        value.ExamEndTemplate ??= "{考试}已结束。";
        value.ExamChangeTemplate ??= "考试安排已变更：{变更}";
        if (!TimeSpan.TryParse(value.DayBeforeReminderTime, out var dayBefore) || dayBefore < TimeSpan.Zero || dayBefore >= TimeSpan.FromHours(24))
            value.DayBeforeReminderTime = "17:30";
        else value.DayBeforeReminderTime = dayBefore.ToString(@"hh\:mm");
        value.DayBeforeTemplate ??= "明天共 {数量} 场考试：首场 {首场} {首场时间}，末场 {末场} {末场时间}。";
    }
}
