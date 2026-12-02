using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Golda.Services;

namespace Golda;

public partial class MainWindow : Window
{
    private readonly GameCatalogService _catalog = new();
    private readonly ProcessOptimizer _optimizer = new();
    private readonly FpsMonitor _fps = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<double> _offSamples = [];
    private readonly List<double> _onSamples = [];
    private int? _capturedPid;
    private bool _optimizationEnabled = true;
    private bool _updatingSelection;
    private DateTime _collectSamplesAfter = DateTime.UtcNow;
    private CancellationTokenSource? _pingCancellation;

    public MainWindow()
    {
        InitializeComponent();
        RefreshGames();
        UpdateOptimizationUi();
        _timer.Tick += (_, _) => UpdateSelectedGame();
        _timer.Start();
        Closed += (_, _) => { _timer.Stop(); _pingCancellation?.Cancel(); _fps.Dispose(); _optimizer.RestoreAll(); };
    }

    private GameEntry? SelectedGame => GameSelector.SelectedItem as GameEntry;

    private async void DetectServer_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is null)
        {
            PingStatusText.Text = "Сначала выбери STALZONE в списке игр на вкладке «Оптимизатор».";
            return;
        }

        DetectServerButton.IsEnabled = false;
        PingStatusText.Text = "Ищу активные подключения STALZONE…";
        PingDetailsText.Text = "Игра должна быть запущена и подключена к серверу.";
        try
        {
            var processIds = FindProcesses(SelectedGame.ProcessName).Select(p =>
            {
                using (p) return p.Id;
            }).ToHashSet();

            if (processIds.Count == 0)
            {
                PingStatusText.Text = "STALZONE не запущена.";
                PingDetailsText.Text = "Запусти игру, зайди на сервер и повтори автоопределение.";
                return;
            }

            var candidates = await Task.Run(() => FindTcpRemoteAddresses(processIds));
            if (candidates.Count == 1)
            {
                PingHostBox.Text = candidates[0];
                PingStatusText.Text = "Найден удалённый адрес TCP-подключения. Проверь, что это игровой сервер.";
                PingDetailsText.Text = "Адрес подставлен автоматически. Нажми «НАЧАТЬ ТЕСТ». Если игра использует UDP, этот адрес может быть служебным, а не игровым.";
            }
            else if (candidates.Count > 1)
            {
                PingHostBox.Text = candidates[0];
                PingStatusText.Text = $"Найдено TCP-адресов: {candidates.Count}. Подставлен первый кандидат.";
                PingDetailsText.Text = "В списке могут быть сервер авторизации, голосовой чат и игровой узел. Проверка не гарантирует, что выбран именно игровой сервер.";
            }
            else
            {
                PingStatusText.Text = "Игровой сервер автоматически не найден.";
                PingDetailsText.Text = "Похоже, игра использует UDP или не имеет активных TCP-подключений. Windows не показывает удалённый адрес UDP-сервера через обычный netstat; не буду подставлять случайный IP.";
            }
        }
        catch (Exception ex)
        {
            PingStatusText.Text = "Не удалось просканировать подключения STALZONE.";
            PingDetailsText.Text = ex.Message;
        }
        finally
        {
            DetectServerButton.IsEnabled = true;
        }
    }

    private static List<string> FindTcpRemoteAddresses(HashSet<int> processIds)
    {
        var start = new ProcessStartInfo("netstat", "-ano -p tcp")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var command = Process.Start(start);
        if (command is null) return [];
        var output = command.StandardOutput.ReadToEnd();
        command.WaitForExit(3000);

        var addresses = new List<string>();
        foreach (var line in output.Split(new[] { (char)13, (char)10 }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5 || !parts[0].Equals("TCP", StringComparison.OrdinalIgnoreCase) ||
                !parts[3].Equals("ESTABLISHED", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(parts[^1], out var pid) || !processIds.Contains(pid))
                continue;

            var endpoint = parts[2];
            var separator = endpoint.LastIndexOf(':');
            if (separator <= 0) continue;
            var address = endpoint[..separator].Trim('[', ']');
            if (address is "*" or "0.0.0.0" or "::" or "::1" or "127.0.0.1") continue;
            if (System.Net.IPAddress.TryParse(address, out _) && !addresses.Contains(address))
                addresses.Add(address);
        }
        return addresses;
    }

    private async void PingStart_Click(object sender, RoutedEventArgs e)
    {
        var host = PingHostBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            PingStatusText.Text = "Сначала укажи IP-адрес или доменное имя сервера.";
            return;
        }

        _pingCancellation?.Cancel();
        _pingCancellation = new CancellationTokenSource();
        var token = _pingCancellation.Token;
        PingStartButton.IsEnabled = false;
        PingStopButton.IsEnabled = true;
        PingStatusText.Text = $"Проверка {host}…";
        PingDetailsText.Text = "Выполняется 30 ICMP-проверок. Не закрывай вкладку до завершения.";
        PingAverageText.Text = "—";
        PingJitterText.Text = "—";
        PingLossText.Text = "—";

        var samples = new List<double>();
        var lost = 0;
        try
        {
            using var ping = new Ping();
            for (var i = 0; i < 30 && !token.IsCancellationRequested; i++)
            {
                try
                {
                    var reply = await ping.SendPingAsync(host, 1800);
                    if (reply.Status == IPStatus.Success)
                        samples.Add(reply.RoundtripTime);
                    else
                        lost++;
                }
                catch
                {
                    lost++;
                }

                var completed = samples.Count + lost;
                if (samples.Count > 0)
                {
                    var average = samples.Average();
                    var jitter = samples.Count > 1
                        ? samples.Zip(samples.Skip(1), (a, b) => Math.Abs(b - a)).Average()
                        : 0;
                    PingAverageText.Text = $"{average:0} ms";
                    PingJitterText.Text = $"{jitter:0.0} ms";
                }
                PingLossText.Text = $"{(lost * 100.0 / completed):0.0}%";
                PingDetailsText.Text = $"Проверок: {completed}/30 · Ответов: {samples.Count} · Потеряно: {lost}";
                if (i < 29 && !token.IsCancellationRequested)
                    await Task.Delay(1000, token);
            }

            if (!token.IsCancellationRequested)
            {
                if (samples.Count == 0)
                    PingStatusText.Text = "Ответов нет. Узел может блокировать ICMP или быть недоступен.";
                else
                {
                    var average = samples.Average();
                    var jitter = samples.Count > 1
                        ? samples.Zip(samples.Skip(1), (a, b) => Math.Abs(b - a)).Average()
                        : 0;
                    PingStatusText.Text = $"Тест завершён. Средний ping: {average:0} мс; jitter: {jitter:0.0} мс; потери: {lost * 100.0 / 30:0.0}%.";
                }
            }
            else
                PingStatusText.Text = "Тест остановлен пользователем.";
        }
        catch (OperationCanceledException)
        {
            PingStatusText.Text = "Тест остановлен пользователем.";
        }
        finally
        {
            PingStartButton.IsEnabled = true;
            PingStopButton.IsEnabled = false;
        }
    }

    private void PingStop_Click(object sender, RoutedEventArgs e)
    {
        _pingCancellation?.Cancel();
        PingStopButton.IsEnabled = false;
    }

    private void RefreshGames()
    {
        var previous = SelectedGame?.ProcessName;
        _updatingSelection = true;
        GameSelector.ItemsSource = _catalog.GetEntries();
        if (!string.IsNullOrWhiteSpace(previous))
            GameSelector.SelectedItem = ((IEnumerable<GameEntry>)GameSelector.ItemsSource)
                .FirstOrDefault(x => x.ProcessName.Equals(previous, StringComparison.OrdinalIgnoreCase));
        if (GameSelector.SelectedIndex < 0 && GameSelector.Items.Count > 0)
            GameSelector.SelectedIndex = 0;
        _updatingSelection = false;
        UpdateSelectedGame();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshGames();

    private void GameSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingSelection) return;
        _optimizer.RestoreAll();
        _fps.Stop();
        _capturedPid = null;
        _offSamples.Clear();
        _onSamples.Clear();
        UpdateComparisonUi();
        UpdateSelectedGame();
    }

    private void Optimization_Click(object sender, RoutedEventArgs e)
    {
        _optimizationEnabled = !_optimizationEnabled;
        _collectSamplesAfter = DateTime.UtcNow.AddSeconds(5);
        if (!_optimizationEnabled) _optimizer.RestoreAll();
        UpdateOptimizationUi();
        UpdateSelectedGame();
    }

    private void Options_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox option && option.IsChecked == false)
            _optimizer.RestoreAll();
        if (!_optimizationEnabled || SelectedGame is null) return;
        UpdateSelectedGame();
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        _optimizer.RestoreAll();
        _optimizationEnabled = false;
        UpdateOptimizationUi();
        StatusText.Text = "Исходные приоритеты восстановлены. Оптимизация выключена.";
        UpdateSelectedGame();
    }

    private void UpdateOptimizationUi()
    {
        if (_optimizationEnabled)
        {
            OptimizationButton.Content = "ВЫКЛЮЧИТЬ ОПТИМИЗАЦИЮ";
            OptimizationButton.Background = new SolidColorBrush(Color.FromRgb(112, 78, 202));
            StatePill.Background = new SolidColorBrush(Color.FromRgb(24, 56, 46));
            StateLabel.Text = "● ОПТИМИЗАЦИЯ ВКЛЮЧЕНА";
            StateLabel.Foreground = new SolidColorBrush(Color.FromRgb(117, 224, 177));
        }
        else
        {
            OptimizationButton.Content = "ВКЛЮЧИТЬ ОПТИМИЗАЦИЮ";
            OptimizationButton.Background = new SolidColorBrush(Color.FromRgb(43, 139, 111));
            StatePill.Background = new SolidColorBrush(Color.FromRgb(58, 39, 43));
            StateLabel.Text = "● ОПТИМИЗАЦИЯ ВЫКЛЮЧЕНА";
            StateLabel.Foreground = new SolidColorBrush(Color.FromRgb(255, 151, 158));
        }
    }

    private void UpdateSelectedGame()
    {
        var selected = SelectedGame;
        if (selected is null)
        {
            SelectedGameText.Text = "Игра не выбрана";
            GameHint.Text = "Выбери программу из списка.";
            CurrentFps.Text = "—";
            FpsSource.Text = "Нет выбранной игры";
            if (_capturedPid is not null) { _optimizer.RestoreAll(); _fps.Stop(); _capturedPid = null; }
            return;
        }

        SelectedGameText.Text = $"{selected.Name}  ·  {selected.ProcessName}.exe";
        var processes = FindProcesses(selected.ProcessName);
        if (processes.Count == 0)
        {
            if (_capturedPid is not null)
            {
                _optimizer.RestoreAll();
                _fps.Stop();
                _capturedPid = null;
            }
            GameHint.Text = selected.Source == "Запущено" ? "Процесс завершился. Ожидание повторного запуска…" : "Программа пока не запущена. Golda начнёт оптимизацию после запуска.";
            CurrentFps.Text = "—";
            FpsSource.Text = "Ожидание запуска выбранной программы";
            GamePriorityText("Не запущена");
            DiscordStatusReset();
            StatusText.Text = "Ожидание процесса " + selected.ProcessName + ".exe";
            return;
        }

        var target = processes[0];
        if (_capturedPid != target.Id)
        {
            _optimizer.RestoreAll();
            _fps.Start(target.Id);
            _capturedPid = target.Id;
            _offSamples.Clear();
            _onSamples.Clear();
            _collectSamplesAfter = DateTime.UtcNow.AddSeconds(5);
            UpdateComparisonUi();
        }

        if (_optimizationEnabled)
        {
            foreach (var process in processes)
            using (process)
                _optimizer.TrySetPriority(process, ProcessPriorityClass.High, out _);
            GamePriorityText("Высокий");
            if (DiscordToggle.IsChecked == true)
            {
                foreach (var discord in Process.GetProcessesByName("Discord"))
                using (discord) _optimizer.TrySetPriority(discord, ProcessPriorityClass.BelowNormal, out _);
            }
            StatusText.Text = "Оптимизация активна для " + selected.ProcessName + ".exe";
        }
        else
        {
            _optimizer.RestoreAll();
            GamePriorityText("Обычный");
            StatusText.Text = "Оптимизация выключена — исходные приоритеты восстановлены";
        }

        var fps = _fps.ReadFps();
        if (fps is > 1 and < 2000)
        {
            CurrentFps.Text = Math.Round(fps.Value).ToString("0");
            FpsSource.Text = "Измерение PresentMon · скользящее среднее 5 сек.";
            if (DateTime.UtcNow >= _collectSamplesAfter)
            {
                (_optimizationEnabled ? _onSamples : _offSamples).Add(fps.Value);
                UpdateComparisonUi();
            }
        }
        else
        {
            CurrentFps.Text = "—";
            FpsSource.Text = _fps.IsAvailable ? "Ожидание данных кадров от PresentMon…" : "Измеритель PresentMon не найден";
        }
    }

    private static List<Process> FindProcesses(string processName)
    {
        try { return Process.GetProcessesByName(processName).ToList(); }
        catch { return []; }
    }

    private void GamePriorityText(string value) => GameHint.Text = "Приоритет выбранного процесса: " + value + ".";
    private void DiscordStatusReset() { }

    private void UpdateComparisonUi()
    {
        var off = _offSamples.Count == 0 ? (double?)null : _offSamples.Average();
        var on = _onSamples.Count == 0 ? (double?)null : _onSamples.Average();
        OffAverage.Text = off.HasValue ? Math.Round(off.Value).ToString("0") : "—";
        OnAverage.Text = on.HasValue ? Math.Round(on.Value).ToString("0") : "—";
        if (off.HasValue && on.HasValue)
        {
            var difference = on.Value - off.Value;
            DifferenceValue.Text = (difference >= 0 ? "+" : "") + Math.Round(difference).ToString("0") + " FPS";
            DifferenceLabel.Text = $"{(difference / off.Value * 100):+0.0;-0.0;0.0}% относительно режима без оптимизации";
            DifferenceValue.Foreground = new SolidColorBrush(difference >= 0
                ? Color.FromRgb(117, 224, 177) : Color.FromRgb(255, 151, 158));
        }
        else
        {
            DifferenceValue.Text = "—";
            DifferenceLabel.Text = off.HasValue ? "Включи оптимизацию для сравнения" : on.HasValue ? "Выключи оптимизацию для базового замера" : "Сначала нужны оба замера";
            DifferenceValue.Foreground = new SolidColorBrush(Color.FromRgb(169, 154, 255));
        }
    }
}
