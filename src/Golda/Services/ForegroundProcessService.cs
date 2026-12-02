using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Golda.Services;

public sealed class ForegroundProcessService
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hWnd, StringBuilder text, int count);

    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "shellexperiencehost", "searchhost", "startmenuexperiencehost",
        "applicationframehost", "textinputhost", "systemsettings", "discord", "taskmgr",
        " devenv", "code", "chrome", "msedge", "firefox", "brave", "opera", "steamwebhelper"
    };

    public Process? GetForegroundProcess(out string windowTitle)
    {
        windowTitle = "";
        var hwnd = GetForegroundWindow();
        if (hwnd == 0) return null;
        var title = new StringBuilder(512);
        _ = GetWindowText(hwnd, title, title.Capacity);
        windowTitle = title.ToString();
        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return null;
        try { return Process.GetProcessById((int)pid); }
        catch { return null; }
    }

    public bool IsLikelyGame(Process process)
    {
        try
        {
            var name = process.ProcessName;
            if (Ignored.Contains(name)) return false;
            if (string.IsNullOrWhiteSpace(process.MainWindowTitle)) return false;
            return true;
        }
        catch { return false; }
    }
}
