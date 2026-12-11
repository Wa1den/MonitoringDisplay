using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;

using static MonitoringDisplay.Text.Loc;

namespace MonitoringDisplay;

/// <summary>
/// Programs that count as games without covering the screen, and where they are picked from:
/// the windows open right now, as in MouseKeep. A list gathered on its own is not needed here;
/// a game that RTSS counts frames for and that fills the screen is recognised anyway.
/// </summary>
public static class GameApps
{
    /// <summary>Programs with a visible titled window, one entry per executable, by name.</summary>
    public static List<GameApp> Running()
    {
        var byPath = new Dictionary<string, GameApp>(StringComparer.OrdinalIgnoreCase);
        int self = Environment.ProcessId;

        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window)) return true;
            var title = new StringBuilder(256);
            if (GetWindowTextW(window, title, title.Capacity) == 0) return true;

            GetWindowThreadProcessId(window, out uint pid);
            if (pid == self) return true;

            string path = PathOf(pid);
            if (path.Length == 0 || byPath.ContainsKey(path)) return true;

            // оболочка Windows держит окна, которые окнами не выглядят
            string file = Path.GetFileName(path);
            if (file.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) ||
                file.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase) ||
                file.Equals("TextInputHost.exe", StringComparison.OrdinalIgnoreCase))
                return true;

            byPath[path] = new GameApp { Path = path, Name = TitleOf(path) };
            return true;
        }, IntPtr.Zero);

        return byPath.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// The executable of a process. Asked with the limited right rather than through
    /// <c>Process.MainModule</c>: a game run as administrator refuses the latter.
    /// </summary>
    public static string PathOf(uint pid)
    {
        if (pid == 0) return "";
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return "";
        try
        {
            var name = new StringBuilder(1024);
            int size = name.Capacity;
            return QueryFullProcessImageNameW(handle, 0, name, ref size) ? name.ToString() : "";
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>The description in the file's properties, else the file name: "Battlefield 6" reads better than "bf6".</summary>
    internal static string TitleOf(string path)
    {
        try
        {
            string? described = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            if (!string.IsNullOrEmpty(described) && !described.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return described;
        }
        catch
        {
            // недоступный файл — не повод терять запись
        }
        return Path.GetFileNameWithoutExtension(path);
    }

    delegate bool EnumProc(IntPtr window, IntPtr param);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumProc callback, IntPtr param);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowTextW(IntPtr window, StringBuilder text, int length);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(int access, bool inherit, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder name, ref int size);

    const int PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
}

/// <summary>Picks one of the programs open right now; <see cref="Result"/> stays null on cancel.</summary>
public sealed class GamePickerDialog : Window
{
    readonly ListBox _list;

    public GameApp? Result { get; private set; }

    public GamePickerDialog(IEnumerable<GameApp> running, Window owner)
    {
        Owner = owner;
        Title = T("game.apps.add");
        Width = 520;
        Height = 480;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var grid = new Grid { Margin = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var note = Ui.Note(T("game.apps.add.note"));
        note.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(note, 0);
        grid.Children.Add(note);

        // имя сверху, путь под ним: у двух программ имя часто одно
        _list = new ListBox();
        foreach (var app in running)
        {
            var item = new StackPanel { Tag = app, Margin = new Thickness(0, 2, 0, 2) };
            item.Children.Add(new TextBlock { Text = app.Name, Foreground = Ui.Fg, FontSize = Ui.TextSize });
            item.Children.Add(new TextBlock { Text = app.Path, Foreground = Ui.FgDim, FontSize = Ui.TextSize - 2, TextTrimming = TextTrimming.CharacterEllipsis });
            _list.Items.Add(item);
        }
        _list.MouseDoubleClick += (_, _) => Accept();
        Grid.SetRow(_list, 1);
        grid.Children.Add(_list);

        var pick = Ui.Btn(T("game.apps.pick"), Accept, accent: true);
        pick.IsDefault = true;
        var cancel = Ui.Btn(T("bar.cancel"), Close);
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(pick);
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 2);
        grid.Children.Add(buttons);

        Content = grid;
    }

    void Accept()
    {
        if (_list.SelectedItem is not FrameworkElement { Tag: GameApp app }) return;
        Result = app;
        DialogResult = true;
    }
}
