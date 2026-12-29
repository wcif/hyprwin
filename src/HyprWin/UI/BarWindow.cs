using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using HyprWin.Core;
using HyprWin.WindowManagement;
using static HyprWin.Win32.Native;
using Rect = HyprWin.Core.Rect;

namespace HyprWin.UI;

/// <summary>
/// The bar on one monitor. It is registered as an "app bar", like the taskbar, so Windows keeps its space free for
/// us: tiling, maximizing and snapping all stay clear of it.
/// </summary>
internal sealed class BarWindow : System.Windows.Window
{
    private const int CallbackMessage = 0x8000 + 50, PositionChanged = 1; // ABN_POSCHANGED

    private BarConfig _config = null!; // set by Configure
    private readonly Action<string, string> _dispatch;
    private readonly List<(Widget Widget, FrameworkElement Element)> _widgets = [];
    private Brush _foreground = null!, _accent = null!, _background = null!;
    private nint _hwnd;

    public BarWindow(BarConfig config, OutputState output, Action<string, string> dispatch)
    {
        (_dispatch, Place) = (dispatch, output.Place);
        Title = "HyprWin bar";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = ShowActivated = false;
        AllowsTransparency = Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Configure(config);
    }

    public (Rect Bounds, double Scale, double ExtraScale) Place { get; }

    public void Configure(BarConfig config)
    {
        _config = config;
        (_foreground, _accent, _background) = (Solid(config.Foreground), Solid(config.Accent), Solid(config.Background));
        Background = new SolidColorBrush(((SolidColorBrush)_background).Color) { Opacity = config.Opacity };
        FontFamily = new FontFamily(config.Font);
        FontSize = config.FontSize;
        Foreground = _foreground;
        _widgets.Clear();

        // The middle is centred on the monitor whatever is next to it.
        var root = new Grid { LayoutTransform = new ScaleTransform(Place.ExtraScale, Place.ExtraScale) };
        root.Children.Add(Section(config.Left, HorizontalAlignment.Left));
        root.Children.Add(Section(config.Center, HorizontalAlignment.Center));
        root.Children.Add(Section(config.Right, HorizontalAlignment.Right));
        Content = root;
        if (_hwnd != 0) Reserve();
    }

    public void Update(OutputState output, IReadOnlyList<string> texts)
    {
        bool showingTabs = output.Tabs.Count != 0 && _widgets.Any(pair => pair.Item1.Kind == "tabs");
        for (int i = 0; i < _widgets.Count; i++)
        {
            var (widget, element) = _widgets[i];
            if (element is StackPanel panel)
            {
                UpdateButtons(panel, widget.Kind == "tabs" ? output.Tabs : output.Workspaces);
                continue;
            }
            string text = widget.Kind switch
            {
                "title" => showingTabs || output.Title.Length == 0 ? "" : Bar.Format(widget, output.Title),
                "layout" => Bar.Format(widget, output.Layout),
                _ => texts.ElementAtOrDefault(i) ?? "",
            };
            ((TextBlock)element).Text = text;
            element.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        Visibility = output.Fullscreen ? Visibility.Hidden : Visibility.Visible;
    }

    private StackPanel Section(IReadOnlyList<Widget> widgets, HorizontalAlignment side)
    {
        var section = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = side, Margin = new Thickness(6, 0, 6, 0) };
        foreach (var widget in widgets)
        {
            FrameworkElement element = widget.Kind is "workspaces" or "tabs" ? new StackPanel { Orientation = Orientation.Horizontal } : new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Place.Bounds.Width / Place.Scale / Place.ExtraScale * 0.4,
            };
            if (widget.Click is { } click)
            {
                element.Cursor = Cursors.Hand;
                element.MouseLeftButtonUp += (_, _) => MainThread.Post(click); // Lua only runs there
            }
            _widgets.Add((widget, element));
            section.Children.Add(element);
        }
        return section;
    }

    private void UpdateButtons(StackPanel panel, IReadOnlyList<BarItem> items)
    {
        if (panel.Tag is IReadOnlyList<BarItem> previous && items.SequenceEqual(previous)) return;
        panel.Tag = items;
        panel.Children.Clear();
        foreach (var item in items)
        {
            var pill = new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = item.Active ? _accent : Brushes.Transparent, // transparent still takes clicks
                Margin = new Thickness(2, 4, 2, 4),
                MinWidth = 22,
                Padding = new Thickness(6, 0, 6, 0),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = item.Name,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = item.Hwnd == 0 ? double.PositiveInfinity
                        : Math.Clamp(Place.Bounds.Width / Place.Scale / Place.ExtraScale * 0.4 / items.Count - 16, 18, 180),
                    Foreground = item.Active ? _background : _foreground,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            pill.MouseLeftButtonUp += (_, _) => _dispatch(item.Hwnd == 0 ? "workspace" : "focuswindow",
                item.Hwnd == 0 ? item.Name : item.Hwnd.ToString());
            panel.Children.Add(pill);
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e) => _dispatch("workspace", e.Delta < 0 ? "next" : "prev");

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource)PresentationSource.FromVisual(this);
        _hwnd = source.Handle;
        SetWindowLong(_hwnd, GWL_EXSTYLE, GetWindowLong(_hwnd, GWL_EXSTYLE) | (int)(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
        source.AddHook((nint _, int message, nint wParam, nint _, ref bool _) =>
        {
            if (message == CallbackMessage && wParam == PositionChanged) Dispatcher.BeginInvoke(Reserve);
            return 0;
        });
        var data = Data();
        if (SHAppBarMessage(ABM_NEW, ref data) != 0) Win32.AppBarRecovery.Record(_hwnd);
        Reserve();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(Reserve); // WPF resizes the window for the new monitor, so place it again
    }

    protected override void OnClosed(EventArgs e)
    {
        var data = Data();
        SHAppBarMessage(ABM_REMOVE, ref data);
        base.OnClosed(e);
    }

    /// <summary>Agrees with Windows on a strip at the edge of the monitor, next to the taskbar if that is on the same side.</summary>
    private void Reserve()
    {
        var bounds = Place.Bounds;
        int height = (int)Math.Round(_config.Height * Place.Scale * Place.ExtraScale);
        var data = Data();
        data.Rect = new RECT { Left = bounds.X, Top = bounds.Y, Right = bounds.Right, Bottom = bounds.Bottom };
        SHAppBarMessage(ABM_QUERYPOS, ref data);
        if (_config.Bottom) data.Rect.Top = data.Rect.Bottom - height;
        else data.Rect.Bottom = data.Rect.Top + height;
        SHAppBarMessage(ABM_SETPOS, ref data);
        SetWindowPos(_hwnd, 0, data.Rect.Left, data.Rect.Top, data.Rect.Right - data.Rect.Left, data.Rect.Bottom - data.Rect.Top, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private unsafe APPBARDATA Data() => new()
    {
        Size = (uint)sizeof(APPBARDATA), Hwnd = _hwnd, CallbackMessage = CallbackMessage, Edge = _config.Bottom ? 3u : 1u,
    };

    private static SolidColorBrush Solid(uint rgb) => new(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
}
