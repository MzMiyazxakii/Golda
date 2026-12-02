using Microsoft.Win32;
using System.Diagnostics;
using System.IO;

namespace Golda.Services;

public sealed record GameEntry(string Name, string ProcessName, string Source)
{
    public override string ToString() => Name + (Source == "Запущено" ? "  •  запущено" : "  •  установлено");
}

public sealed class GameCatalogService
{
    private static readonly string[] UninstallKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    ];

    public IReadOnlyList<GameEntry> GetEntries()
    {
        var entries = new Dictionary<string, GameEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(process.MainWindowTitle) || string.IsNullOrWhiteSpace(process.ProcessName))
                        continue;
                    var key = process.ProcessName;
                    entries[key] = new GameEntry(process.MainWindowTitle, key, "Запущено");
                }
                catch { }
            }
        }

        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        foreach (var keyPath in UninstallKeys)
        {
            try
            {
                using var root = hive.OpenSubKey(keyPath);
                if (root is null) continue;
                foreach (var subName in root.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = root.OpenSubKey(subName);
                        var displayName = sub?.GetValue("DisplayName") as string;
                        var icon = sub?.GetValue("DisplayIcon") as string;
                        if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(icon)) continue;
                        var executable = ExtractExecutable(icon);
                        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable)) continue;
                        var processName = Path.GetFileNameWithoutExtension(executable);
                        if (string.IsNullOrWhiteSpace(processName) || entries.ContainsKey(processName)) continue;
                        entries[processName] = new GameEntry(displayName, processName, "Установлено");
                    }
                    catch { }
                }
            }
            catch { }
        }

        return entries.Values.OrderByDescending(x => x.Source == "Запущено")
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static string? ExtractExecutable(string displayIcon)
    {
        var value = displayIcon.Trim();
        if (value.StartsWith('"'))
        {
            var end = value.IndexOf('"', 1);
            if (end > 1) return Environment.ExpandEnvironmentVariables(value[1..end]);
        }
        var comma = value.LastIndexOf(',');
        if (comma > 0) value = value[..comma];
        value = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        return value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? value : null;
    }
}
