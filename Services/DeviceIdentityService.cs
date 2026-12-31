using ClassIsland.ExamReminder.Models;

namespace ClassIsland.ExamReminder.Services;

public sealed class DeviceIdentityService
{
    private readonly PluginSettingsStore _store;
    private readonly MachineFingerprintProvider _fingerprintProvider;

    public DeviceIdentityService(
        PluginSettingsStore store,
        MachineFingerprintProvider fingerprintProvider)
    {
        _store = store;
        _fingerprintProvider = fingerprintProvider;
    }

    public void EnsureCurrentIdentity()
    {
        var fingerprint = _fingerprintProvider.TryGetHash();
        if (string.IsNullOrWhiteSpace(fingerprint))
        {
            _store.Update(settings =>
            {
                settings.IdentityStatus = "unverified";
                settings.LastStatus = "无法验证当前电脑身份，暂不执行复制检测";
            });
            return;
        }

        _store.Update(settings =>
        {
            if (string.IsNullOrWhiteSpace(settings.MachineFingerprintHash))
            {
                settings.IdentitySchemaVersion = PluginSettings.CurrentIdentitySchemaVersion;
                settings.MachineFingerprintHash = fingerprint;
                settings.IdentityStatus = "active";
                settings.LastIdentityVerifiedAt = DateTimeOffset.Now;
                return;
            }

            if (!string.Equals(settings.MachineFingerprintHash, fingerprint, StringComparison.Ordinal))
            {
                RotateUnsafe(settings, fingerprint, "检测到插件配置来自另一台电脑，已生成新的设备身份，请重新绑定班级");
                return;
            }

            settings.IdentitySchemaVersion = PluginSettings.CurrentIdentitySchemaVersion;
            settings.IdentityStatus = "active";
            settings.LastIdentityVerifiedAt = DateTimeOffset.Now;
        });
    }

    public bool RotateAfterServerConflict()
    {
        var fingerprint = _fingerprintProvider.TryGetHash();
        if (string.IsNullOrWhiteSpace(fingerprint))
        {
            _store.Update(settings =>
            {
                settings.IdentityStatus = "unverified";
                settings.LastStatus = "检测到设备身份冲突，但无法读取当前电脑身份";
            });
            return false;
        }

        _store.Update(settings =>
            RotateUnsafe(settings, fingerprint, "设备身份已更新，请重新绑定当前班级"));
        return true;
    }

    private static void RotateUnsafe(PluginSettings settings, string fingerprint, string status)
    {
        settings.PluginInstanceId = $"classisland-{Guid.NewGuid():N}";
        settings.ClientSecret = PluginSettings.CreateSecret();
        settings.IdentitySchemaVersion = PluginSettings.CurrentIdentitySchemaVersion;
        settings.MachineFingerprintHash = fingerprint;
        settings.IdentityStatus = "pending_rebind";
        settings.LastIdentityVerifiedAt = DateTimeOffset.Now;
        settings.IdentityRotatedAt = DateTimeOffset.Now;
        settings.PendingPairToken = string.Empty;
        settings.PairExpiresAt = null;
        settings.BoundClassTag = string.Empty;
        settings.IsPaired = false;
        settings.ViewerOnline = false;
        settings.LastViewerConfirmedAt = null;
        settings.LastStatus = status;
    }
}
