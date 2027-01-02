using System.IO.Compression;
using System.Security.Cryptography;
using ClassIsland.Core;
using ClassIsland.ExamReminder.Models;
using YamlDotNet.RepresentationModel;

namespace ClassIsland.ExamReminder.Services;

// ClassIsland 2.1.0.1 consumes this queue on startup. Never replace loaded assemblies ourselves.
public sealed class PluginUpdateInstaller(PluginSettingsStore store, ExamBoardClient client)
{
    public string UnavailableReason(PluginUpdateState? update)
    {
        if (update is not { Status: "manual_required", PackageReady: true }) return "当前没有待安装的版本包。";
        if (update.Package is null || update.CommandId.Length == 0) return "旧任务没有完整版本包信息，请重新下发，或使用手动导入。";
        if (!Version.TryParse(AppBase.AppVersion, out var host) || host != new Version(2, 1, 0, 1))
            return "一键安装目前适配 ClassIsland 2.1.0.1；当前宿主请使用手动导入。";
        return "";
    }

    public async Task InstallAndRestartAsync(PluginSettings owner, PluginUpdateState update, CancellationToken cancellationToken)
    {
        await QueueForNextStartAsync(owner, update, cancellationToken);
        Restart();
    }

    public static void Restart()
    {
        try { AppBase.Current.Restart(); }
        catch (Exception ex)
        {
            throw new InvalidOperationException("安装包已提交宿主，但重启未完成。请手动重启 ClassIsland 后核对版本。" + ex.Message, ex);
        }
    }

    public async Task QueueForNextStartAsync(PluginSettings owner, PluginUpdateState update, CancellationToken cancellationToken)
    {
        var unavailable = UnavailableReason(update);
        if (unavailable.Length > 0) throw new InvalidOperationException(unavailable);
        var bytes = await File.ReadAllBytesAsync(store.StagedUpdatePath, cancellationToken);
        await Task.Run(() => ValidatePackage(bytes, update), cancellationToken);
        // Recheck the task immediately before handing the package to the host.
        await client.ValidateUpdatePackageAsync(owner, update, cancellationToken);
        var queue = Path.Combine(CommonDirectories.AppCacheFolderPath, "PluginPackages");
        store.SubmitSchoolUpdate(owner, update, () => WritePackageToQueue(queue, bytes));
    }

    private static void WritePackageToQueue(string queue, byte[] bytes)
    {
        Directory.CreateDirectory(queue);
        foreach (var queued in Directory.EnumerateFiles(queue, "*.cipx"))
        {
            using var archive = ZipFile.OpenRead(queued);
            var manifest = archive.GetEntry("manifest.yml");
            if (manifest is null) continue;
            using var reader = new StreamReader(manifest.Open());
            var yaml = new YamlStream();
            yaml.Load(reader);
            if (yaml.Documents.FirstOrDefault()?.RootNode is YamlMappingNode root &&
                root.Children.TryGetValue(new YamlScalarNode("id"), out var id) && id is YamlScalarNode { Value: "classisland.exam-reminder" })
                throw new IOException("ClassIsland 已有本插件的待安装包，请先处理该包并重启，再检查学校更新。");
        }
        var destination = Path.Combine(queue, "classisland.exam-reminder.cipx");
        var temporary = destination + ".novora.tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, destination); // Never overwrite a package queued by the host or the user.
    }

    private static void ValidatePackage(byte[] bytes, PluginUpdateState update)
    {
        var package = update.Package!;
        if (bytes.Length != package.Bytes || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装包完整性校验失败，请让管理员重新下发版本包。");
        using var stream = new MemoryStream(bytes, false);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (Path.IsPathRooted(name) || name.Contains(':') || name.Split('/').Any(x => x is "." or "..") || !names.Add(name))
                throw new InvalidDataException("插件包包含不安全或重复的文件路径，不能自动安装。");
        }
        var manifest = zip.GetEntry("manifest.yml");
        if (manifest is null || manifest.Length > 65536) throw new InvalidDataException("插件包缺少有效的 manifest.yml。");
        using var reader = new StreamReader(manifest.Open());
        var yaml = new YamlStream();
        yaml.Load(reader);
        if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root)
            throw new InvalidDataException("插件清单格式无效。");
        string Field(string name) => root.Children.TryGetValue(new YamlScalarNode(name), out var node) && node is YamlScalarNode scalar ? scalar.Value ?? "" : "";
        if (Field("id") != "classisland.exam-reminder" || Field("version") != update.TargetVersion ||
            Field("entranceAssembly") != "ClassIsland.ExamReminder.dll" || zip.GetEntry("ClassIsland.ExamReminder.dll") is null)
            throw new InvalidDataException("安装包的插件标识、版本或入口程序集与任务不符。");
        if (!Version.TryParse(Field("apiVersion"), out var api) || api > Version.Parse(AppBase.AppVersion))
            throw new InvalidDataException("插件包声明的宿主 API 版本不兼容。");
        if (root.Children.TryGetValue(new YamlScalarNode("supportedOSPlatforms"), out var platforms) &&
            (platforms is not YamlSequenceNode list || !list.Children.OfType<YamlScalarNode>().Any(x => string.Equals(x.Value, "Windows", StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("插件包不支持当前 Windows 平台。");
        if (root.Children.TryGetValue(new YamlScalarNode("dependencies"), out var dependencies) && dependencies is YamlMappingNode { Children.Count: > 0 })
            throw new InvalidDataException("此版本包含额外插件依赖，请使用 ClassIsland 插件管理页安装。");
    }
}
