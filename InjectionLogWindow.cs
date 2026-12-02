using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Hexor;

public sealed class InjectionLogWindow : Window
{
    readonly TextBox textBox;
    readonly DispatcherTimer refreshTimer;
    string lastRendered = "";

    public InjectionLogWindow()
    {
        Title = "Hexor Injection Logs";
        Width = 980;
        Height = 520;
        MinWidth = 520;
        MinHeight = 280;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x14));
        Foreground = Brushes.WhiteSmoke;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanResize;

        var root = new DockPanel { Margin = new Thickness(10) };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var hint = new TextBlock
        {
            Text = "Injection logs (F12 to toggle). Only visible in this window.",
            Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xB3)),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        DockPanel.SetDock(hint, Dock.Left);
        header.Children.Add(hint);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var copyBtn = MakeButton("Copy");
        copyBtn.Click += (_, _) => { try { Clipboard.SetText(textBox.Text ?? ""); } catch { } };
        var clearBtn = MakeButton("Clear");
        clearBtn.Click += (_, _) => { InjectionLog.Clear(); RefreshLog(force: true); };
        actions.Children.Add(copyBtn);
        actions.Children.Add(clearBtn);
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        textBox = new TextBox
        {
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1F)),
            Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xF0)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x44)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
        };
        root.Children.Add(textBox);
        Content = root;

        refreshTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        refreshTimer.Tick += (_, _) => RefreshLog(force: false);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            if (e.Key == Key.F12) { Close(); e.Handled = true; }
        };

        Loaded += (_, _) => { RefreshLog(force: true); refreshTimer.Start(); };
        Closed += (_, _) => { refreshTimer.Stop(); InjectionLog.Changed -= OnInjectionLogChanged; };
        InjectionLog.Changed += OnInjectionLogChanged;
    }

    void OnInjectionLogChanged()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => RefreshLog(force: false)));
    }

    void RefreshLog(bool force)
    {
        var text = InjectionLog.RenderText();
        if (!force && string.Equals(text, lastRendered, StringComparison.Ordinal)) return;
        var wasAtEnd = textBox.VerticalOffset + textBox.ViewportHeight >= textBox.ExtentHeight - 4;
        lastRendered = text;
        textBox.Text = text;
        if (wasAtEnd || force)
            textBox.ScrollToEnd();
    }

    static Button MakeButton(string text)
    {
        return new Button
        {
            Content = text,
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(10, 4, 10, 4),
            MinWidth = 72,
            Background = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x2E)),
            Foreground = Brushes.WhiteSmoke,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x55)),
        };
    }
}
