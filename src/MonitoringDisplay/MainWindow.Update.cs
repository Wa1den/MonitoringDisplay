using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using static MonitoringDisplay.Text.Loc;

namespace MonitoringDisplay;

/// <summary>
/// The notice of a newer release and the install from the window, as in Rimlight
/// (Docs/Решения.md, «Обновление из окна программы»): a card above the page, a toast while
/// the window is out of sight, the notes in <see cref="UpdateWindow"/> and the hand-over to
/// the new copy here.
/// </summary>
public sealed partial class MainWindow
{
    Release? _release;
    string? _updateError;
    Border _updateCard = null!;
    TextBlock _updateText = null!;
    Button _updateButton = null!, _updateClose = null!;

    /// <summary>
    /// Lets go of the single-instance mutex and starts the new copy; the app owns the mutex and
    /// the command line. Takes whether to start minimized, returns null once the new copy is
    /// up, otherwise what happened, with the mutex taken back.
    /// </summary>
    public Func<bool, Task<string?>>? HandOff { get; set; }

    /// <summary>A sandbox run installs what it finds without the window, to check the hand-over.</summary>
    public bool InstallWithoutAsking { get; set; }

    Border BuildUpdateCard()
    {
        _updateText = new TextBlock
        {
            Foreground = Ui.Fg,
            FontSize = Ui.TextSize,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        _updateButton = Ui.Btn(T("update.details"), OpenUpdateWindow, accent: true);

        // скрыта до следующего запуска: ничего не записывается, и если релиз всё ещё новее,
        // следующий запуск скажет о нём снова
        _updateClose = new Button
        {
            Content = new TextBlock { Text = "", FontFamily = Ui.IconFont, FontSize = 12 },
            Padding = new Thickness(8, 6, 8, 6),
            VerticalAlignment = VerticalAlignment.Center,
            // у кнопки шрифт значков, подсказка его унаследовала бы
            ToolTip = new TextBlock { Text = T("update.hide"), FontFamily = new FontFamily("Segoe UI") }
        };
        _updateClose.Click += (_, _) => _updateCard.Visibility = Visibility.Collapsed;

        var dock = new DockPanel();
        DockPanel.SetDock(_updateClose, Dock.Right);
        DockPanel.SetDock(_updateButton, Dock.Right);
        dock.Children.Add(_updateClose);
        dock.Children.Add(_updateButton);
        dock.Children.Add(_updateText);

        var card = Ui.Card(dock);
        card.Padding = new Thickness(12);
        card.Margin = new Thickness(0, 0, CardGutter, 10);
        card.Visibility = Visibility.Collapsed;
        return card;
    }

    /// <summary>
    /// Says once, on the way in, that a newer release exists. Silent otherwise, including when
    /// the check itself failed, which is not news the user asked for. Not awaited by the
    /// caller: a slow answer from GitHub must not hold up the panel.
    /// </summary>
    async Task AnnounceUpdateAsync()
    {
        var found = await UpdateCheck.FindNewerAsync();
        if (found == null) return;

        _release = found;
        string text = T("update.available", found.Version.ToString(3));
        Log.Write("обновление", $"вышла версия {found.Version.ToString(3)}");

        // Окно может быть в трее или свёрнуто: тогда о версии говорит и уведомление. Карточка
        // остаётся в любом случае, пропущенное уведомление следа не оставляет.
        if (OutOfSight && _tray != null)
            _tray.Balloon(text, () => { ShowFromTray(); OpenUpdateWindow(); });

        ShowUpdateCard(text);

        if (InstallWithoutAsking)
        {
            string? why = Updater.WhyNot(found);
            if (why != null) { ShowUpdateCard(why, warn: true); return; }
            var progress = new Progress<(long Done, long Total)>(_ => { });
            string? error = await Updater.DownloadAsync(found, progress, default);
            if (error != null) { ShowUpdateCard(error, warn: true); return; }
            await InstallUpdateAsync(found);
        }
    }

    void ShowUpdateCard(string text, bool warn = false)
    {
        _updateText.Text = text;
        _updateText.Foreground = warn ? Ui.Warn : Ui.Fg;
        _updateCard.Visibility = Visibility.Visible;
    }

    /// <summary>The notes and the install button; the install itself runs from here.</summary>
    async void OpenUpdateWindow()
    {
        if (_release == null || OwnedWindows.Count > 0) return;

        var window = new UpdateWindow(this, _release, _updateError);
        if (window.ShowDialog() == true) await InstallUpdateAsync(_release);
    }

    /// <summary>
    /// Swaps the downloaded file in and hands over to the new copy. The settings are saved and
    /// the page's browser is let go first, because the new copy reads the one and would attach
    /// to the other. If the new copy does not report in, the old file is back in place by the
    /// time the hand-off returns, and this copy brings its panel back.
    /// </summary>
    async Task InstallUpdateAsync(Release release)
    {
        string version = release.Version.ToString(3);

        string? error = Updater.Swap();
        if (error == null)
        {
            ShowUpdateCard(T("update.restarting", version));
            _updateButton.IsEnabled = false;
            _updateClose.IsEnabled = false;

            Log.Write("обновление", "переход на " + version);
            // как при выходе: сохраняется применённое, несохранённые правки остаются в окне
            if (!_sandbox) SaveWindowGeometry();
            _saved.Save();
            bool minimized = OutOfSight;
            await _host.ReleaseViewsAsync();

            error = HandOff == null ? "no hand-off" : await HandOff(minimized);
            if (error == null)
            {
                // без этого значок висит в трее, пока над ним не проведут мышью
                _tray?.Dispose();
                Environment.Exit(0);
                return;
            }

            _host.RestoreViews();
            _updateButton.IsEnabled = true;
            _updateClose.IsEnabled = true;
            error = T("update.failed.start", version, error);
        }

        _updateError = error;
        ShowUpdateCard(error, warn: true);
    }
}
