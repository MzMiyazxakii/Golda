using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Golda.Services;

namespace Golda;

public partial class MainWindow : Window
{
    private readonly ForegroundProcessService _foreground = new();
    private readonly ProcessOptimizer _optimizer = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int? _activeGamePid;

    public MainWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => UpdateGameMode();
        _timer.Start();
        Closed += (_, _) => { _timer.Stop(); _optimizer.RestoreAll(); };
    }

    private void UpdateGameMode()
    {
        using var foreground = _foreground.GetForegroundProcess(out var title);
        if (foreground is null || !_foreground.IsLikelyGame(foreground))
        {
            if (_activeGamePid is not null)
            {
                _optimizer.RestoreAll();
                _activeGamePid = null;
                StatusText.Text = "Игра неактивна — исходные настройки восстановлены";
            }
            GameName.Text = "Игра пока не обнаружена";
            WindowTitle.Text = "Переключись в окно игры";
            GamePriority.Text = "Обычный";
            DiscordStatus.Text = "Ожидание";
            ModeLabel.Text = "ОЖИДАНИЕ ИГРЫ";
            return;
        }

        var pid = foreground.Id;
        if (_activeGamePid != pid)
        {
            _optimizer.RestoreAll();
            _activeGamePid = pid;
        }

        GameName.Text = foreground.ProcessName;
        WindowTitle.Text = string.IsNullOrWhiteSpace(title) ? "Активное приложение" : title;

        if (GameBoostToggle.IsChecked == true)
        {
            if (_optimizer.TrySetPriority(foreground, ProcessPriorityClass.High, out var result))
            {
                GamePriority.Text = "Высокий";
                StatusText.Text = result;
            }
            else GamePriority.Text = "Не удалось";
        }
        else GamePriority.Text = "Без изменений";

        var discordFound = false;
        foreach (var process in Process.GetProcessesByName("Discord"))
        {
            using (process)
            {
                discordFound = true;
                if (DiscordBoostToggle.IsChecked == true)
                    _optimizer.TrySetPriority(process, ProcessPriorityClass.BelowNormal, out _);
            }
        }
        DiscordStatus.Text = !discordFound ? "Не запущен" : DiscordBoostToggle.IsChecked == true ? "Пониженный приоритет" : "Без изменений";
        ModeLabel.Text = "ИГРОВОЙ РЕЖИМ";
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        _optimizer.RestoreAll();
        _activeGamePid = null;
        StatusText.Text = "Исходные приоритеты восстановлены";
        GamePriority.Text = "Обычный";
        DiscordStatus.Text = "Восстановлено";
    }
}
