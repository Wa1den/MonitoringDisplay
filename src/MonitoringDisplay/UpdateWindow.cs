using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using static MonitoringDisplay.Text.Loc;

namespace MonitoringDisplay;

/// <summary>
/// The release notes and the install button. Closes with DialogResult true once the new
/// file is downloaded and checked; swapping it in and restarting is left to the main
/// window, which owns the panel, the settings and the browser that have to be let go first.
/// </summary>
public sealed class UpdateWindow : Window
{
    readonly Release _release;
    readonly TextBlock _status;
    readonly ProgressBar _progress;
    readonly Button _install;
    CancellationTokenSource? _download;

    public UpdateWindow(Window owner, Release release, string? lastError)
    {
        _release = release;

        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Width = 560;
        Title = T("update.title", release.Version.ToString(3));
        Icon = owner.Icon;

        var root = new DockPanel { Margin = new Thickness(20, 16, 20, 20) };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        _install = Ui.Btn(T("update.install"), () => _ = InstallAsync(), accent: true);
        var github = Ui.Btn(T("update.open"), () => Ui.OpenUrl(release.Page));
        // Esc закрывает окно и прерывает скачивание
        var close = Ui.Btn(T("update.close"), Close);
        close.IsCancel = true;
        close.Margin = new Thickness(0);

        buttons.Children.Add(_install);
        buttons.Children.Add(github);
        buttons.Children.Add(close);

        _status = new TextBlock
        {
            FontSize = Ui.TextSize,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0),
            Visibility = Visibility.Collapsed
        };
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);

        _progress = new ProgressBar { Height = 4, Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        DockPanel.SetDock(_progress, Dock.Bottom);
        root.Children.Add(_progress);

        var notes = new TextBlock
        {
            Text = release.Notes.Length > 0 ? release.Notes : T("update.nonotes"),
            FontSize = Ui.TextSize,
            Foreground = Ui.Fg,
            TextWrapping = TextWrapping.Wrap
        };
        root.Children.Add(new ScrollViewer
        {
            Content = notes,
            MaxHeight = 380,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            // полоса прокрутки Fluent ложится поверх текста
            Padding = new Thickness(0, 0, 14, 0)
        });

        Content = root;

        // Причина, по которой установить нельзя, выводится сразу: кнопки тогда нет, и без
        // пояснения непонятно, куда она делась.
        string? whyNot = Updater.WhyNot(release);
        if (whyNot != null)
        {
            _install.Visibility = Visibility.Collapsed;
            Say(whyNot);
        }
        else if (lastError != null)
        {
            Say(lastError, warn: true);
        }

        Closing += (_, _) => _download?.Cancel();
    }

    void Say(string text, bool warn = false)
    {
        _status.Text = text;
        _status.Foreground = warn ? Ui.Warn : Ui.FgDim;
        _status.Visibility = Visibility.Visible;
    }

    async Task InstallAsync()
    {
        _install.IsEnabled = false;
        _progress.Value = 0;
        _progress.Maximum = 1;
        _progress.Visibility = Visibility.Visible;
        Say(T("update.downloading", 0.0, _release.Size / 1048576.0));

        _download = new CancellationTokenSource();
        var progress = new Progress<(long Done, long Total)>(p =>
        {
            if (p.Total > 0) _progress.Value = (double)p.Done / p.Total;
            Say(T("update.downloading", p.Done / 1048576.0, Math.Max(p.Total, p.Done) / 1048576.0));
        });

        string? error = await Updater.DownloadAsync(_release, progress, _download.Token);

        // окно закрыли во время скачивания: файл уже удалён, сообщать некому
        if (_download.IsCancellationRequested) return;

        if (error != null)
        {
            _progress.Visibility = Visibility.Collapsed;
            _install.IsEnabled = true;
            Say(error, warn: true);
            return;
        }

        Say(T("update.restarting", _release.Version.ToString(3)));
        DialogResult = true;
    }
}
