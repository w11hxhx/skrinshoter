using System;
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
    private readonly VideoAnnotationToolbar controls;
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

        toolbar = new ToolbarWindow { WindowStyle = WindowStyle.None, AllowsTransparency = true,
            Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight, Owner = overlay };
        controls = new VideoAnnotationToolbar(canvas, settings, toolbar, SetInput, Dispose);
        toolbar.Content = controls;
        toolbar.Closed += (_, __) => Dispose();
        toolbar.PreviewKeyDown += EscapeDrawing;
        toolbar.Show();
        toolbar.SetPosition(new Point(bounds.X + 12, bounds.Y + 12), activate: false);
        toolbar.UpdateLayout();
        toolbar.SizeChanged += (_, __) => KeepOnScreen();
        KeepOnScreen();
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render,
            (_, __) => canvas.Advance(), overlay.Dispatcher);
        SetInput(true);
        }
        catch { Dispose(); throw; }
    }
    private void KeepOnScreen()
    {
        if (disposed || !toolbar.IsVisible) return;
        var area = toolbar.GetMonitor().GetWorkingArea();
        var dpi = VisualTreeHelper.GetDpi(toolbar);
        var origin = toolbar.PointToScreen(new Point());
        toolbar.SetPosition(new Point(
            Math.Max(area.Left, Math.Min(origin.X, area.Right - toolbar.ActualWidth * dpi.DpiScaleX)),
            Math.Max(area.Top, Math.Min(origin.Y, area.Bottom - toolbar.ActualHeight * dpi.DpiScaleY))), activate: false);
    }

    private void EscapeDrawing(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SetInput(false); e.Handled = true; return; }
        if (paused || !enabled || Keyboard.FocusedElement is TextBox || canvas.HasActiveStroke) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) canvas.Undo();
        else if ((Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) ||
                 (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z)) canvas.Redo();
        else return;
        e.Handled = true;
    }
    private void SetInput(bool value)
    {
        enabled = value && !paused;
        var handle = new HWND(new WindowInteropHelper(overlay).Handle);
        int style = PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        PInvoke.SetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, enabled ? (style | 0x80) & ~0x20 : style | 0x80 | 0x20);
        canvas.Background = enabled ? new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) : null;
        if (!enabled) { canvas.CancelStroke(); canvas.ReleaseMouseCapture(); }
        controls?.ShowInput(enabled);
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
