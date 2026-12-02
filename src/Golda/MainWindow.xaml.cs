using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Golda.Services;
using Velopack;
using Velopack.Sources;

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
    private readonly UpdateManager _updateManager = new(new GithubSource("https://github.com/MzMiyazxakii/Golda", null, false));
    private bool _updateCheckRunning;

    public MainWindow()
    {
        InitializeComponent();
        RefreshGames();
        UpdateOptimizationUi();
        Loaded += async (_, _) => await CheckForUpdatesAsync(silent: true);
        _timer.Tick += (_, _) => UpdateSelectedGame();
        _timer.Start();
        Closed += (_, _) => { _timer.Stop(); _pingCancellation?.Cancel(); _fps.Dispose(); _optimizer.RestoreAll(); };
    }

    private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesAsync(silent: false);
    }

    private async Task CheckForUpdatesAsync(bool silent)
    {
        if (_updateCheckRunning) return;
        _updateCheckRunning = true;
        UpdateButton.IsEnabled = false;
        var original = UpdateButton.Content;
        UpdateButton.Content = "ПРОВЕРКА…";
        try
        {
            if (!_updateManager.IsInstalled)
            {
                if (!silent)
                    MessageBox.Show("Автообновление доступно после установки Golda через Golda-Setup.exe. Портативный запуск из папки не поддерживает безопасное обновление.", "Golda", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var update = await _updateManager.CheckForUpdatesAsync();
            if (update is null)
            {
                if (!silent) MessageBox.Show("У тебя установлена последняя версия Golda.", "Golda", MessageBoxButton.OK, MessageBoxImage.Information);
                UpdateButton.Content = "АКТУАЛЬНАЯ ВЕРСИЯ";
                return;
            }

            var version = update.TargetFullRelease.Version.ToString();
            var answer = MessageBox.Show($"Доступна новая версия Golda: {version}.\n\nСкачать и установить обновление сейчас?", "Обновление Golda", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (answer != MessageBoxResult.Yes)
            {
                UpdateButton.Content = "ДОСТУПНО ОБНОВЛЕНИЕ";
                return;
            }

            UpdateButton.Content = "ЗАГРУЗКА…";
            await _updateManager.DownloadUpdatesAsync(update, progress =>
                Dispatcher.Invoke(() => UpdateButton.Content = $"ЗАГРУЗКА {progress}%"));
            UpdateButton.Content = "УСТАНОВКА…";
            _optimizer.RestoreAll();
            _fps.Dispose();
            _updateManager.ApplyUpdatesAndRestart(update);
        }
        catch (Exception ex)
        {
            if (!silent)
                MessageBox.Show("Не удалось проверить или установить обновление.\n\n" + ex.Message, "Golda — обновление", MessageBoxButton.OK, MessageBoxImage.Warning);
            UpdateButton.Content = "ОБНОВЛЕНИЕ НЕДОСТУПНО";
        }
        finally
        {
            _updateCheckRunning = false;
            UpdateButton.IsEnabled = true;
            if (UpdateButton.Content?.ToString() == "ПРОВЕРКА…")
                UpdateButton.Content = original;
        }
    }

    private GameEntry? SelectedGame => GameSelector.SelectedItem as GameEntry;

    private async void StalzoneStart_Click(object sender, RoutedEventArgs e)
    {
        if (_pingCancellation is { IsCancellationRequested: false })
            return;

        _pingCancellation = new CancellationTokenSource();
        var token = _pingCancellation.Token;
        StalzoneStartButton.IsEnabled = false;
        StalzoneStopButton.IsEnabled = true;
        StalzoneStatusText.Text = "Ищу запущенный процесс STALZONE…";
        var gateway = GetDefaultGateway();
        var gatewaySamples = new List<double>();
        var internetSamples = new List<double>();
        var gatewayLoss = 0;
        var internetLoss = 0;
        using var ping = new Ping();

        try
        {
            while (!token.IsCancellationRequested)
            {
                var game = FindStalzoneProcess();
                if (game is null)
                {
                    StalzoneProcessText.Text = "STALZONE не обнаружена. Запусти игру и подключись к серверу.";
                    StalzoneStatusText.Text = "Ожидание процесса игры.";
                    StalzoneDetailsText.Text = "Автопоиск проверяет имя процесса и путь к исполняемому файлу. Выбор Discord в основном списке не влияет на эту вкладку.";
                }
                else
                {
                    using (game)
                    {
                        StalzoneProcessText.Text = $"Найдена игра: {game.ProcessName}.exe · PID {game.Id}";
                        var network = await Task.Run(() => ReadProcessNetworkInfo(game.Id), token);
                        StalzoneNetworkText.Text = $"UDP-порты: {network.UdpPorts.Count} · TCP-узлы: {network.TcpPeers.Count}";
                        var udp = network.UdpPorts.Count == 0 ? "не обнаружены" : string.Join(", ", network.UdpPorts.Take(12));
                        var tcp = network.TcpPeers.Count == 0 ? "нет активных TCP-сессий" : string.Join(", ", network.TcpPeers.Take(8));
                        StalzoneDetailsText.Text = $"Локальные UDP-порты процесса: {udp}. Удалённые TCP-адреса: {tcp}. UDP-адрес сервера не раскрывается таблицей UDP-сокетов Windows.";
                        StalzoneStatusText.Text = "Игра обнаружена. Проверяю локальную сеть и доступность интернета; это не измерение серверного хитрега.";
                    }
                }

                if (gateway is not null)
                {
                    var gw = await SendPingSafe(ping, gateway, token);
                    if (gw.HasValue) gatewaySamples.Add(gw.Value); else gatewayLoss++;
                    GatewayPingText.Text = gatewaySamples.Count == 0 ? "нет ответа" : $"{gatewaySamples.Average():0} ms";
                }
                else GatewayPingText.Text = "нет шлюза";

                var internet = await SendPingSafe(ping, "1.1.1.1", token);
                if (internet.HasValue) internetSamples.Add(internet.Value); else internetLoss++;
                InternetPingText.Text = internetSamples.Count == 0 ? "нет ответа" : $"{internetSamples.Average():0} ms";

                var total = internetSamples.Count + internetLoss;
                var jitter = internetSamples.Count > 1
                    ? internetSamples.Zip(internetSamples.Skip(1), (left, right) => Math.Abs(right - left)).Average()
                    : 0;
                NetworkQualityText.Text = $"{jitter:0.0} ms / {(total == 0 ? 0 : internetLoss * 100.0 / total):0.0}%";
                await Task.Delay(1000, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StalzoneStatusText.Text = "Ошибка мониторинга.";
            StalzoneDetailsText.Text = ex.Message;
        }
        finally
        {
            StalzoneStartButton.IsEnabled = true;
            StalzoneStopButton.IsEnabled = false;
            if (StalzoneStatusText.Text.StartsWith("Игра обнаружена", StringComparison.Ordinal))
                StalzoneStatusText.Text = "Мониторинг остановлен.";
        }
    }

    private void StalzoneStop_Click(object sender, RoutedEventArgs e)
    {
        _pingCancellation?.Cancel();
        StalzoneStopButton.IsEnabled = false;
    }

    private static async Task<double?> SendPingSafe(Ping ping, string host, CancellationToken token)
    {
        try
        {
            var reply = await ping.SendPingAsync(host, 900).WaitAsync(token);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private static string? GetDefaultGateway()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().GatewayAddresses)
                .Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a))
                ?.ToString();
        }
        catch { return null; }
    }

    private static Process? FindStalzoneProcess()
    {
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var name = process.ProcessName;
                var path = process.MainModule?.FileName ?? "";
                if (name.Contains("stalzone", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("stalcraft", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("STALZONE", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("STALCRAFT", StringComparison.OrdinalIgnoreCase))
                    return process;
            }
            catch { }
            process.Dispose();
        }
        return null;
    }

    private static (List<string> UdpPorts, List<string> TcpPeers) ReadProcessNetworkInfo(int processId)
    {
        var udpPorts = new List<string>();
        var tcpPeers = new List<string>();
        var start = new ProcessStartInfo("netstat", "-ano")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var command = Process.Start(start);
        if (command is null) return (udpPorts, tcpPeers);
        var output = command.StandardOutput.ReadToEnd();
        command.WaitForExit(4000);

        foreach (var line in output.Split(new[] { (char)13, (char)10 }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4 || !int.TryParse(parts[^1], out var pid) || pid != processId)
                continue;

            if (parts[0].Equals("UDP", StringComparison.OrdinalIgnoreCase))
            {
                var endpoint = parts[1];
                var separator = endpoint.LastIndexOf(':');
                if (separator >= 0)
                {
                    var port = endpoint[(separator + 1)..].Trim(']', '[');
                    if (int.TryParse(port, out _) && !udpPorts.Contains(port)) udpPorts.Add(port);
                }
            }
            else if (parts[0].Equals("TCP", StringComparison.OrdinalIgnoreCase) &&
                     parts.Length >= 5 && parts[3].Equals("ESTABLISHED", StringComparison.OrdinalIgnoreCase))
            {
                var endpoint = parts[2];
                if (!tcpPeers.Contains(endpoint)) tcpPeers.Add(endpoint);
            }
        }
        return (udpPorts, tcpPeers);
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
