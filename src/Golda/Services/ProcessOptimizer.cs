using System.Diagnostics;

namespace Golda.Services;

public sealed class ProcessOptimizer
{
    private readonly Dictionary<int, ProcessPriorityClass> _originalPriorities = new();

    public bool TrySetPriority(Process process, ProcessPriorityClass priority, out string message)
    {
        try
        {
            if (!_originalPriorities.ContainsKey(process.Id))
                _originalPriorities[process.Id] = process.PriorityClass;
            process.PriorityClass = priority;
            message = $"{process.ProcessName}: {priority}";
            return true;
        }
        catch (Exception ex)
        {
            message = $"{SafeName(process)}: не удалось изменить приоритет ({ex.Message})";
            return false;
        }
    }

    public void RestoreAll()
    {
        foreach (var item in _originalPriorities.ToArray())
        {
            try
            {
                using var process = Process.GetProcessById(item.Key);
                process.PriorityClass = item.Value;
            }
            catch { /* Process exited or access was denied. */ }
        }
        _originalPriorities.Clear();
    }

    private static string SafeName(Process p)
    {
        try { return p.ProcessName; } catch { return "Процесс"; }
    }
}
