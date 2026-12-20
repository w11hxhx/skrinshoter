using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Common;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace SkrinshoterApp;

public sealed class VideoAnnotationSession : IDisposable
{
    private sealed class ToolbarWindow : FramelessWindow { protected override bool ExcludeFromCapture => true; }
    private readonly Window overlay;
    private readonly ToolbarWindow toolbar;
    private readonly DispatcherTimer timer;
    private readonly VideoAnnotationCanvas canvas;
    private readonly Button mode;
    private bool enabled, paused, disposed;
    public event EventHandler Closed;
    public VideoAnnotationSession(System.Drawing.Rectangle bounds, SettingsManager settings)
    {
        canvas = new VideoAnnotationCanvas { LifetimeSeconds = settings.Settings.VideoAnnotationLifetimeSeconds };
        overlay = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true,
            Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            Content = canvas, ShowActivated = false, Width = 1, Height = 1 };
        overlay.SourceInitialized += (_, __) => SetInput(false);
        overlay.PreviewKeyDown += EscapeDrawing;
        overlay.MouseRightButtonDown += (_, e) => { SetInput(false); e.Handled = true; };
        overlay.Closed += (_, __) => Dispose();
        try
        {
        overlay.Show();
        overlay.SetPosition(new Point(bounds.X, bounds.Y), activate: false);
        var dpi = VisualTreeHelper.GetDpi(overlay);
        overlay.Width = bounds.Width / dpi.DpiScaleX; overlay.Height = bounds.Height / dpi.DpiScaleY;

        var panel = new WrapPanel { Margin = new Thickness(8) };
        toolbar = new ToolbarWindow { WindowStyle = WindowStyle.None, AllowsTransparency = true,
            Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height, Width = 670, Owner = overlay,
            Content = new Border { CornerRadius = new CornerRadius(8), Background = Brushes.WhiteSmoke,
                BorderBrush = Brushes.DimGray, BorderThickness = new Thickness(1), Child = panel } };
        var title = new TextBlock { Text = "Рисование · Esc / правая кнопка — мышь", Margin = new Thickness(6), VerticalAlignment = VerticalAlignment.Center };
        title.MouseLeftButtonDown += (_, __) => toolbar.DragMove();
        panel.Children.Add(title);
        mode = AddButton(panel, "Рисовать", () => SetInput(!enabled));
        AddButton(panel, "Очистить", canvas.ClearAll);
        AddButton(panel, "Закрыть", Dispose);
        foreach (var tool in new[] { VideoAnnotationTool.Pen, VideoAnnotationTool.Arrow, VideoAnnotationTool.Line,
            VideoAnnotationTool.Rectangle, VideoAnnotationTool.Ellipse, VideoAnnotationTool.Text })
        {
            string label = new[] { "Перо", "Стрелка", "Линия", "Рамка", "Овал", "Текст" }[(int)tool];
            AddButton(panel, label, () => { canvas.Tool = tool; SetInput(true); });
        }
        var text = new TextBox { Text = "Текст", Width = 90, Margin = new Thickness(3), ToolTip = "Текст пометки: выберите инструмент Текст и щёлкните в области записи" };
        text.TextChanged += (_, __) => canvas.AnnotationText = text.Text;
        panel.Children.Add(text);
        foreach (var ink in new[] { Brushes.Red, Brushes.Gold, Brushes.LimeGreen, Brushes.DodgerBlue, Brushes.White })
        {
            var button = AddButton(panel, "●", () => canvas.Ink = ink);
            button.Foreground = ink; button.FontSize = 18;
        }
        var width = new ComboBox { Width = 52, Margin = new Thickness(3), ItemsSource = new[] { 2, 4, 8, 12 }, SelectedItem = 4, ToolTip = "Толщина линии" };
        width.SelectionChanged += (_, __) => canvas.Thickness = (int)width.SelectedItem;
        panel.Children.Add(width);
        panel.Children.Add(new TextBlock { Text = "Исчезать через", Margin = new Thickness(5), VerticalAlignment = VerticalAlignment.Center });
        var lifetime = new ComboBox { Width = 58, Margin = new Thickness(3), ItemsSource = new[] { 1, 3, 5, 10, 30, 60, settings.Settings.VideoAnnotationLifetimeSeconds }.Distinct().OrderBy(x => x).ToArray(),
            SelectedItem = settings.Settings.VideoAnnotationLifetimeSeconds, ToolTip = "Время жизни новых пометок, секунд" };
        lifetime.SelectionChanged += (_, __) => {
            if (lifetime.SelectedItem is int seconds) { canvas.LifetimeSeconds = seconds;
                settings.Settings.VideoAnnotationLifetimeSeconds = seconds; settings.SaveSettings(); }
        };
        panel.Children.Add(lifetime);
        toolbar.Closed += (_, __) => Dispose();
        toolbar.PreviewKeyDown += EscapeDrawing;
        toolbar.Show();
        toolbar.SetPosition(new Point(bounds.X + 12, bounds.Y + 12), activate: false);
        toolbar.UpdateLayout();
        var workArea = overlay.GetMonitor().GetWorkingArea();
        var toolbarDpi = VisualTreeHelper.GetDpi(toolbar);
        toolbar.SetPosition(new Point(
            Math.Max(workArea.Left, Math.Min(bounds.X + 12, workArea.Right - toolbar.ActualWidth * toolbarDpi.DpiScaleX)),
            Math.Max(workArea.Top, Math.Min(bounds.Y + 12, workArea.Bottom - toolbar.ActualHeight * toolbarDpi.DpiScaleY))), activate: false);
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render,
            (_, __) => canvas.Advance(), overlay.Dispatcher);
        SetInput(true);
        }
        catch { Dispose(); throw; }
    }
    private static Button AddButton(System.Windows.Controls.Panel panel, string label, Action action)
    {
        var button = new Button { Content = label, Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(2) };
        button.Click += (_, __) => action(); panel.Children.Add(button); return button;
    }
    private void EscapeDrawing(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) { SetInput(false); e.Handled = true; } }
    private void SetInput(bool value)
    {
        enabled = value && !paused;
        var handle = new HWND(new WindowInteropHelper(overlay).Handle);
        int style = PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        PInvoke.SetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, enabled ? (style | 0x80) & ~0x20 : style | 0x80 | 0x20);
        canvas.Background = enabled ? new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) : null;
        if (!enabled) { canvas.CancelStroke(); canvas.ReleaseMouseCapture(); }
        if (mode != null) mode.Content = enabled ? "Управлять экраном" : "Рисовать";
        if (enabled) overlay.Activate();
    }
    public void SetPaused(bool value)
    {
        paused = value; SetInput(false); canvas.ClearAll(); toolbar.IsEnabled = !value;
    }
    public void ToggleDrawing() { if (!disposed) { toolbar.Show(); SetInput(!enabled); } }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; timer?.Stop(); canvas?.ClearAll(); toolbar?.Close(); overlay?.Close();
        Closed?.Invoke(this, EventArgs.Empty);
    }
}
