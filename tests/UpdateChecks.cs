using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using ClassIsland.Core;
using ClassIsland.ExamReminder.Models;
using ClassIsland.ExamReminder.Services;
using YamlDotNet.RepresentationModel;

internal static class UpdateChecks
{
    public static void Render(Action<bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "exam-update-ui-" + Guid.NewGuid().ToString("N"));
        var store = new PluginSettingsStore(root);
        store.Update(s => { s.BaseUrl = "https://school.example.test"; s.IsPaired = true; });
        using var host = Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder().Build();
        ClassIsland.Shared.IAppHost.Host = host;
        using var client = new ExamBoardClient(store);
        using var suppression = new ReminderSuppressionService(store, null!);
        var identity = new DeviceIdentityService(store, new MachineFingerprintProvider());
        using var sync = new ExamSyncService(store, client, null!, new ExternalUriLauncher(), suppression, identity);
        using var announcements = new AnnouncementService(store);
        store.SaveSchoolUpdate(store.Snapshot(), new PluginUpdateState { TargetVersion = "0.3.11.0", Status = "queued", UpdateMode = "on_restart" });
        var page = new ClassIsland.ExamReminder.Views.ExamReminderSettingsPage(store, client, sync, new ExternalUriLauncher(), suppression, announcements, identity);
        var card = (Avalonia.Controls.Control)page.GetType().GetField("_updateCard", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
        ((Avalonia.Controls.Panel)card.Parent!).Children.Remove(card);
        var capture = typeof(Program).GetMethod("Capture", BindingFlags.Static | BindingFlags.NonPublic)!;
        capture.Invoke(null, [card, "update-queued-plugin-light.png", Avalonia.Styling.ThemeVariant.Light, 680, 500, 0]);
        capture.Invoke(null, [card, "update-queued-plugin-narrow.png", Avalonia.Styling.ThemeVariant.Dark, 420, 620, 0]);
        var button = (Avalonia.Controls.Button)page.GetType().GetField("_installUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
        check(button.IsEnabled && button.Content?.ToString() == "立即重启使更新生效", "queued update offers an optional user-initiated restart");
    }

    public static async Task Run(Action<bool, string> check)
    {
        check(System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(YamlStream).Assembly.Location).FileVersion == "18.1.2.0",
            "update checks use the fixed YamlDotNet 18.1.2 runtime");
        var recursiveYaml = new YamlStream();
        recursiveYaml.Load(new StringReader("? &loop [*loop]\n: value\n"));
        check(recursiveYaml.Documents.Count == 1, "recursive YAML mapping keys do not exhaust the stack");
        var root = Path.Combine(Path.GetTempPath(), "exam-update-check-" + Guid.NewGuid().ToString("N"));
        var rootProperty = typeof(CommonDirectories).GetProperty(nameof(CommonDirectories.AppRootFolderPath))!;
        var oldRoot = rootProperty.GetValue(null);
        rootProperty.SetValue(null, root);
        try
        {
            var store = new PluginSettingsStore(Path.Combine(root, "settings"));
            store.Update(s => { s.BaseUrl = "https://school.example.test"; s.IsPaired = true; });
            using var handler = new ProtocolHandler();
            using var http = new HttpClient(handler);
            using var client = new ExamBoardClient(store, http);
            using var sync = new ExamSyncService(store, client, null!, new ExternalUriLauncher(), null!, null!);
            var receive = typeof(ExamSyncService).GetMethod("ReceiveUpdateAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var restore = typeof(ExamSyncService).GetMethod("RestoreUpdateState", BindingFlags.Instance | BindingFlags.NonPublic)!;
            const string target = "0.3.11.0";
            byte[] bytes;
            using (var stream = new MemoryStream())
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    using (var writer = new StreamWriter(zip.CreateEntry("manifest.yml").Open()))
                        writer.Write($"id: classisland.exam-reminder\nversion: {target}\nentranceAssembly: ClassIsland.ExamReminder.dll\napiVersion: 2.0.0.0\n");
                    zip.CreateEntry("ClassIsland.ExamReminder.dll"); // Queue-only fixture; never loaded.
                }
                bytes = stream.ToArray();
            }
            var package = new PluginUpdatePackage("release-check", bytes.Length, 1, Convert.ToHexString(SHA256.HashData(bytes)));
            var management = new PluginManagementResponse { DesiredVersion = target, UpdateStatus = "running" };
            PluginManagementCommand Command(string id, string mode) => new() { Id = id, Action = "plugin.install-update",
                Payload = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(new {
                    targetVersion = target, releaseId = package.ReleaseId, bytes = package.Bytes, partsTotal = 1, sha256 = package.Sha256, updateMode = mode }))! };
            void Stage(PluginManagementCommand c, string mode) => store.SaveSchoolUpdate(store.Snapshot(), new PluginUpdateState {
                CommandId = c.Id, TargetVersion = target, Package = package, UpdateMode = mode,
                CacheId = Guid.NewGuid().ToString("N"), PackageReady = true, Status = "manual_required" }, bytes);
            Task Receive(PluginManagementCommand c) => (Task)receive.Invoke(sync, [store.Snapshot(), management, c, CancellationToken.None])!;
            void ValidRelease() => handler.Responses.Enqueue(JsonSerializer.Serialize(new { ok = true, release = new {
                id = package.ReleaseId, pluginId = "classisland.exam-reminder", version = target, bytes = package.Bytes,
                partsTotal = 1, sha256 = package.Sha256, minHostVersion = "1.0.0.0" } }));
            var destination = Path.Combine(CommonDirectories.AppCacheFolderPath, "PluginPackages", "classisland.exam-reminder.cipx");
            var manual = Command("manual", "manual"); Stage(manual, "manual");
            handler.Responses.Enqueue("{\"ok\":true}"); await Receive(manual);
            check(store.Settings.SchoolUpdate?.Status == "manual_required" && !File.Exists(destination), "manual mode waits for local confirmation");
            var automatic = Command("automatic", "on_restart");
            ValidRelease(); handler.Responses.Enqueue("{\"ok\":true}"); await Receive(automatic);
            check(store.Settings.SchoolUpdate is { Status: "queued", AutoSubmitAttempted: true } && File.ReadAllBytes(destination).SequenceEqual(bytes), "automatic mode queues the verified package without restarting the host");
            check(handler.LastBody!.Contains("\"status\":\"queued\""), "queued receipt is not installation success");
            handler.Responses.Enqueue("{\"ok\":true}"); await Receive(automatic);
            check(store.Settings.SchoolUpdate?.Status == "queued", "duplicate command does not submit the package twice");
            restore.Invoke(sync, null);
            check(store.Settings.SchoolUpdate is { Status: "failed", AutoSubmitAttempted: true }, "startup on old version stops automatic submission");
            handler.Responses.Enqueue("{\"ok\":true}");
            var apply = typeof(ExamSyncService).GetMethod("ApplyManagementAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)apply.Invoke(sync, [new ExamBoardBootstrapResponse { Management = management }, store.Snapshot(), CancellationToken.None])!;
            check(store.Settings.SchoolUpdate?.Status == "failed" && handler.LastBody!.Contains("\"status\":\"failed\""), "lost queued receipt cannot hide a failed startup or cause an automatic retry");
            handler.Responses.Enqueue("{\"ok\":true}"); await Receive(automatic);
            check(store.Settings.SchoolUpdate?.Status == "failed", "failed startup is not automatically retried");
            var conflict = Command("conflict", "on_restart"); Stage(conflict, "on_restart");
            ValidRelease(); handler.Responses.Enqueue("{\"ok\":true}"); await Receive(conflict);
            check(store.Settings.SchoolUpdate is { Status: "manual_required", AutoSubmitAttempted: true } && store.Settings.SchoolUpdate.Error.Contains("待安装包") && File.ReadAllBytes(destination).SequenceEqual(bytes), "queue conflicts preserve the existing package and fall back to manual handling");
            var revoked = Command("revoked", "on_restart"); Stage(revoked, "on_restart");
            handler.Failures.Enqueue((System.Net.HttpStatusCode.Conflict, "{\"ok\":false,\"code\":\"PLUGIN_UPDATE_UNAVAILABLE\"}"));
            handler.Responses.Enqueue("{\"ok\":true}"); await Receive(revoked);
            check(store.Settings.SchoolUpdate is { Status: "manual_required", AutoSubmitAttempted: true } && store.Settings.SchoolUpdate.Error.Contains("暂停") && File.ReadAllBytes(destination).SequenceEqual(bytes), "task revocation during final validation prevents submission");
            var current = store.Snapshot().SchoolUpdate!;
            store.SaveSchoolUpdate(store.Snapshot(), current with { TargetVersion = ExamBoardClient.ClientVersion, Status = "queued" });
            restore.Invoke(sync, null);
            check(store.Settings.SchoolUpdate?.Status == "installed", "only the actually running target version confirms success");
        }
        finally { rootProperty.SetValue(null, oldRoot); }
    }
}
