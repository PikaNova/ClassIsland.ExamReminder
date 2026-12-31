using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace ClassIsland.ExamReminder.Services;

public sealed class MachineFingerprintProvider
{
    private const string FingerprintPrefix = "novora-device-v2|";

    public string? TryGetHash()
    {
        var machineId = OperatingSystem.IsWindows()
            ? ReadWindowsMachineId()
            : OperatingSystem.IsLinux()
                ? ReadLinuxMachineId()
                : null;
        if (string.IsNullOrWhiteSpace(machineId))
        {
            return null;
        }

        var normalized = machineId.Trim();
        var payload = Encoding.UTF8.GetBytes(FingerprintPrefix + normalized);
        return Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
    }

    private static string? ReadWindowsMachineId()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        return key?.GetValue("MachineGuid")?.ToString();
    }

    private static string? ReadLinuxMachineId()
    {
        foreach (var path in new[] { "/etc/machine-id", "/var/lib/dbus/machine-id" })
        {
            try
            {
                if (File.Exists(path))
                {
                    var value = File.ReadAllText(path).Trim();
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        return value;
                    }
                }
            }
            catch (IOException)
            {
                // Try the next platform-provided machine identifier.
            }
            catch (UnauthorizedAccessException)
            {
                // Try the next platform-provided machine identifier.
            }
        }

        return null;
    }
}
