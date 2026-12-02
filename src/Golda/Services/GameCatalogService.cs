using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Golda.Services;

public sealed record GameEntry(string Name, string ProcessName, string Source, ImageSource? Icon);

public sealed class GameCatalogService
{
    private static readonly string[] UninstallKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    ];

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr IconHandle;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, out ShellFileInfo info, uint infoSize, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    private const uint SHGFI_ICON = 0x100;
    private const uint SHGFI_SMALLICON = 0x1;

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
                    string? path = null;
                    try { path = process.MainModule?.FileName; } catch { }
                    entries[process.ProcessName] = CreateEntry(process.MainWindowTitle, process.ProcessName, "Запущено", path);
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

    private static GameEntry CreateEntry(string name, string processName, string source, string? executablePath) =>
        new(name, processName, source, GetIcon(executablePath));

    private static ImageSource? GetIcon(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        IntPtr iconHandle = IntPtr.Zero;
        try
        {
            var result = SHGetFileInfo(path, 0, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), SHGFI_ICON | SHGFI_SMALLICON);
            iconHandle = info.IconHandle;
            if (result == IntPtr.Zero || iconHandle == IntPtr.Zero) return null;
            var bitmap = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                iconHandle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
            bitmap.Freeze();
            return bitmap;
        }
        catch { return null; }
        finally
        {
            if (iconHandle != IntPtr.Zero) DestroyIcon(iconHandle);
        }
    }

    private static void AddExecutable(Dictionary<string, GameEntry> entries, string name, string? executable, string source)
    {
        if (string.IsNullOrWhiteSpace(executable)) return;
        executable = Environment.ExpandEnvironmentVariables(executable.Trim().Trim('"'));
        if (!File.Exists(executable)) return;
        var processName = Path.GetFileNameWithoutExtension(executable);
        if (!string.IsNullOrWhiteSpace(processName) && !entries.ContainsKey(processName))
            entries[processName] = CreateEntry(name, processName, source, executable);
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