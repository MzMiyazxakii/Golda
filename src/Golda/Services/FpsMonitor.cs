using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace Golda.Services;

public sealed class FpsMonitor : IDisposable
{
    private Process? _capture;
    private string? _csvPath;
    public bool IsAvailable => File.Exists(Path.Combine(AppContext.BaseDirectory, "PresentMon.exe"));

    public void Start(int processId)
    {
        Stop();
        var exe = Path.Combine(AppContext.BaseDirectory, "PresentMon.exe");
        if (!File.Exists(exe)) return;
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Golda");
        Directory.CreateDirectory(directory);
        _csvPath = Path.Combine(directory, $"frames-{processId}.csv");
        try { File.Delete(_csvPath); } catch { }
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "--process_id", processId.ToString(CultureInfo.InvariantCulture), "--output_file", _csvPath, "--no_console_stats", "--v1_metrics", "--terminate_on_proc_exit" })
            start.ArgumentList.Add(arg);
        try { _capture = Process.Start(start); } catch { _capture = null; }
    }

    public double? ReadFps()
    {
        if (_capture is null || _capture.HasExited || string.IsNullOrWhiteSpace(_csvPath) || !File.Exists(_csvPath)) return null;
        try
        {
            using var stream = new FileStream(_csvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var header = reader.ReadLine();
            if (header is null) return null;
            var columns = ParseCsv(header);
            var timeIndex = columns.FindIndex(x => x.Equals("TimeInSeconds", StringComparison.OrdinalIgnoreCase));
            var frameIndex = columns.FindIndex(x => x.Equals("msBetweenPresents", StringComparison.OrdinalIgnoreCase));
            if (timeIndex < 0 || frameIndex < 0) return null;

            // Read only the tail of the growing capture file to keep Golda lightweight.
            const long tailBytes = 512 * 1024;
            if (stream.Length > tailBytes)
            {
                stream.Seek(-tailBytes, SeekOrigin.End);
                reader.DiscardBufferedData();
                _ = reader.ReadLine(); // discard a potentially incomplete first row
            }

            var frames = new List<(double Time, double Ms)>();
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                var cells = ParseCsv(line);
                if (cells.Count <= Math.Max(timeIndex, frameIndex)) continue;
                if (double.TryParse(cells[timeIndex], NumberStyles.Float, CultureInfo.InvariantCulture, out var time) &&
                    double.TryParse(cells[frameIndex], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0 && ms < 1000)
                    frames.Add((time, ms));
            }
            if (frames.Count < 10) return null;
            var recent = frames.Where(x => x.Time >= frames[^1].Time - 5.0).Select(x => x.Ms).ToArray();
            return recent.Length < 5 ? null : 1000.0 / recent.Average();
        }
        catch { return null; }
    }

    public void Stop()
    {
        try { if (_capture is not null && !_capture.HasExited) _capture.Kill(true); } catch { }
        _capture?.Dispose();
        _capture = null;
        _csvPath = null;
    }

    private static List<string> ParseCsv(string line)
    {
        var result = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"') { value.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (c == ',' && !quoted) { result.Add(value.ToString()); value.Clear(); }
            else value.Append(c);
        }
        result.Add(value.ToString());
        return result;
    }

    public void Dispose() => Stop();
}