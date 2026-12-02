using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Golda.Services;

public sealed record GameEntry(string Name, string ProcessName, string Source);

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
                    if (!string.IsNullOrWhiteSpace(process.MainWindowTitle) && !string.IsNullOrWhiteSpace(process.ProcessName))
                        entries[process.ProcessName] = new GameEntry(process.MainWindowTitle, process.ProcessName, "Запущено");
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
                        var name = sub?.GetValue("DisplayName") as string;
                        var icon = sub?.GetValue("DisplayIcon") as string;
                        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(icon))
                            AddExecutable(entries, name, ExtractExecutable(icon), "Установлено");
                    }
                    catch { }
                }
            }
            catch { }
        }
        foreach (var startMenu in new[] { Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) })
        {
            if (string.IsNullOrWhiteSpace(startMenu) || !Directory.Exists(startMenu)) continue;
            try
            {
                foreach (var shortcut in Directory.EnumerateFiles(startMenu, "*.lnk", SearchOption.AllDirectories))
                {
                    try { AddExecutable(entries, Path.GetFileNameWithoutExtension(shortcut), ResolveShortcut(shortcut), "Установлено"); }
                    catch { }
                }
            }
            catch { }
        }
        return entries.Values.OrderByDescending(x => x.Source == "Запущено").ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static void AddExecutable(Dictionary<string, GameEntry> entries, string name, string? executable, string source)
    {
        if (string.IsNullOrWhiteSpace(executable)) return;
        executable = Environment.ExpandEnvironmentVariables(executable.Trim().Trim('"'));
        if (!File.Exists(executable)) return;
        var processName = Path.GetFileNameWithoutExtension(executable);
        if (!string.IsNullOrWhiteSpace(processName) && !entries.ContainsKey(processName))
            entries[processName] = new GameEntry(name, processName, source);
    }

    private static string? ExtractExecutable(string icon)
    {
        var value = icon.Trim();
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

    private static string? ResolveShortcut(string path)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type is null) return null;
        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(type);
            dynamic automation = shell!;
            shortcut = automation.CreateShortcut(path);
            dynamic link = shortcut;
            return (string?)link.TargetPath;
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }
}