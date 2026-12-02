using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace Golda.Services;

public sealed class FpsMonitor : IDisposable
{
    private Process? _capture;
    private string? _csvPath;
    private string? _lastError;
    private long _lastReadLength = -1;
    private double? _cachedFps;

    public bool IsAvailable => File.Exists(Path.Combine(AppContext.BaseDirectory, "PresentMon.exe"));
    public string? CaptureError => _lastError;

    public void Start(int processId)
    {
        Stop();
        var exe = Path.Combine(AppContext.BaseDirectory, "PresentMon.exe");
        if (!File.Exists(exe))
        {
            _lastError = "PresentMon.exe отсутствует в папке программы";
            return;
        }

        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Golda");
        Directory.CreateDirectory(directory);
        _csvPath = Path.Combine(directory, $"frames-{processId}.csv");
        try { File.Delete(_csvPath); } catch { }

        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        // v1 metrics intentionally provide TimeInSeconds + msBetweenPresents,
        // which are stable and sufficient for an FPS estimate.
        foreach (var arg in new[]
        {
            "--process_id", processId.ToString(CultureInfo.InvariantCulture),
            "--output_file", _csvPath,
            "--no_console_stats",
            "--v1_metrics",
            "--restart_as_admin",
            "--stop_existing_session",
            "--session_name", $"Golda-{processId}",
            "--terminate_on_proc_exit"
        })
            start.ArgumentList.Add(arg);

        try
        {
            _capture = new Process { StartInfo = start, EnableRaisingEvents = true };
            _capture.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    _lastError = e.Data.Trim();
            };
            _capture.Start();
            _capture.BeginErrorReadLine();
            _capture.BeginOutputReadLine();
            _startedAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            _capture?.Dispose();
            _capture = null;
        }
    }

    public double? ReadFps()
    {
        if (_capture is null) return null;
        try
        {
            if (_capture.HasExited)
            {
                if (string.IsNullOrWhiteSpace(_lastError))
                    _lastError = $"PresentMon завершился (код {_capture.ExitCode})";
                return null;
            }

            if (string.IsNullOrWhiteSpace(_csvPath) || !File.Exists(_csvPath))
                return null;

            using var stream = new FileStream(_csvPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, true);
            var header = reader.ReadLine();
            if (header is null) return null;

            var columns = ParseCsv(header);
            var timeIndex = columns.FindIndex(x => x.Trim().TrimStart('\uFEFF').Equals("TimeInSeconds", StringComparison.OrdinalIgnoreCase));
            var frameIndex = columns.FindIndex(x => x.Trim().Equals("msBetweenPresents", StringComparison.OrdinalIgnoreCase));
            if (timeIndex < 0 || frameIndex < 0)
            {
                _lastError = "Неизвестный формат CSV от PresentMon";
                return null;
            }

            // Avoid reparsing an unchanged capture file on every UI tick.
            if (stream.Length == _lastReadLength) return _cachedFps;
            _lastReadLength = stream.Length;

            // Read only a small recent tail to keep the monitor lightweight.
            const long tailBytes = 128 * 1024;
            if (stream.Length > tailBytes)
            {
                stream.Seek(-tailBytes, SeekOrigin.End);
                reader.DiscardBufferedData();
                _ = reader.ReadLine();
            }

            var frames = new List<(double Time, double Ms)>();
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                var cells = ParseCsv(line);
                if (cells.Count <= Math.Max(timeIndex, frameIndex)) continue;
                if (double.TryParse(cells[timeIndex], NumberStyles.Float, CultureInfo.InvariantCulture, out var time) &&
                    double.TryParse(cells[frameIndex], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) &&
                    ms > 0 && ms < 1000)
                    frames.Add((time, ms));
            }

            if (frames.Count < 5) return null;
            var latestTime = frames[^1].Time;
            var recent = frames.Where(x => x.Time >= latestTime - 5.0).ToArray();
            if (recent.Length < 5) return null;

            // FPS from average frame time over the recent sample window.
            var averageFrameMs = recent.Average(x => x.Ms);
            _cachedFps = averageFrameMs > 0 ? 1000.0 / averageFrameMs : null;
            return _cachedFps;
        }
        catch (IOException) { return null; }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            return null;
        }
    }

    public void Stop()
    {
        try
        {
            if (_capture is not null && !_capture.HasExited)
                _capture.Kill(true);
        }
        catch { }
        _capture?.Dispose();
        _capture = null;
        _csvPath = null;
        _lastError = null;
        _lastReadLength = -1;
        _cachedFps = null;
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
