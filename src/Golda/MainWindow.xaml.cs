using System.Diagnostics;
using System.IO;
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
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly List<double> _offSamples = [];
    private readonly List<double> _onSamples = [];
    private int? _capturedPid;
    private bool _optimizationEnabled = true;
    private bool _updatingSelection;
    private DateTime _collectSamplesAfter = DateTime.UtcNow;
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
        Closed += (_, _) => { _timer.Stop(); _fps.Dispose(); _optimizer.RestoreAll(); };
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
                SetPriorityIfNeeded(process, ProcessPriorityClass.High);
            GamePriorityText("Высокий");
            if (DiscordToggle.IsChecked == true)
            {
                foreach (var discord in Process.GetProcessesByName("Discord"))
                using (discord) SetPriorityIfNeeded(discord, ProcessPriorityClass.BelowNormal);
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
                var samples = _optimizationEnabled ? _onSamples : _offSamples;
                samples.Add(fps.Value);
                if (samples.Count > 300) samples.RemoveAt(0);
                UpdateComparisonUi();
            }
        }
        else
        {
            CurrentFps.Text = "—";
            FpsSource.Text = _fps.CaptureError is { Length: > 0 } error ? "PresentMon: " + error : _fps.IsAvailable ? "Ожидание данных кадров от PresentMon…" : "Измеритель PresentMon не найден";
        }
    }

    private void SetPriorityIfNeeded(Process process, ProcessPriorityClass target)
    {
        try
        {
            if (process.HasExited || process.PriorityClass == target) return;
            _optimizer.TrySetPriority(process, target, out _);
        }
        catch { }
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
