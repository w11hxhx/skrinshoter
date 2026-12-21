using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using System.Windows.Shapes;

namespace SkrinshoterApp;

internal sealed class VideoAnnotationToolbar : Panel
{
    private readonly StackPanel root = new StackPanel();
    private readonly StackPanel tools = Row();
    private readonly StackPanel options = Row();
    private readonly Border divider = new Border { Height = 1, Margin = new Thickness(9,0,9,0) };
    private readonly StackPanel choices = Row();
    private readonly TextBox text = new TextBox { Text = "Текст", Margin = new Thickness(10,4,10,9),
        Padding = new Thickness(6,4,6,4), MaxLength = 256, Visibility = Visibility.Collapsed };
    private readonly Dictionary<VideoAnnotationTool, ToggleButton> buttons = new();
    private readonly VideoAnnotationCanvas canvas;
    private readonly Action<bool> setInput;
    private readonly Button mode, fold, undo, redo, clear;
    private bool enabled, collapsed;

    private static StackPanel Row() => new StackPanel { Orientation = Orientation.Horizontal };
    private static T Resource<T>(string key) => (T)Application.Current.FindResource(key);
    private static Image Icon(string id) => new Image { Source = Resource<ImageSource>(id), Width = 24, Height = 24 };
    private static Grid Glyph(string glyph, bool selected = false)
    {
        var box = new Grid { Width = 24, Height = 24 };
        box.Children.Add(new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            FontSize = 18, Text = glyph,
            Foreground = Resource<Brush>(selected ? "PanelButton.Checked.Color" : "PanelButton.Normal.Color") });
        return box;
    }

    private static Grid Pointer()
    {
        var box = new Grid { Width = 24, Height = 24 };
        box.Children.Add(new Path { Data = Geometry.Parse("M5,2 L20,14 L13,14 L17,21 L14,22 L10,15 L5,20 Z"),
            Stroke = Resource<Brush>("PanelButton.Normal.Color"), StrokeThickness = 1.7, StrokeLineJoin = PenLineJoin.Round });
        return box;
    }

    private static void Hint(FrameworkElement element, string label)
    {
        var tip = new ToolTip { Content = label };
        // WPF creates the tooltip's own HWND only when it opens.
        tip.Opened += (_, __) => {
            if (PresentationSource.FromVisual(tip) is HwndSource source)
                PInvoke.SetWindowDisplayAffinity(new HWND(source.Handle), WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE);
        };
        element.ToolTip = tip;
        AutomationProperties.SetName(element, label);
    }

    private static Button Add(StackPanel row, string name, string label, object image, Action click, int width = 40)
    {
        var button = new Button { Style = Resource<Style>("PanelButtonStyle"), Name = name,
            Content = image, Width = width };
        Hint(button, label);
        button.Click += (_, __) => click();
        row.Children.Add(button);
        return button;
    }

    public VideoAnnotationToolbar(VideoAnnotationCanvas canvas, SettingsManager settings, Window window,
        Action<bool> setInput, Action close)
    {
        this.canvas = canvas;
        this.setInput = setInput;
        Style = Resource<Style>("PanelStyle");
        Content = root;
        var top = Row();
        root.Children.Add(top);
        var grip = new TextBlock { Text = "⠿", Cursor = Cursors.SizeAll, FontSize = 20,
            Foreground = Brushes.Gray, Width = 24, TextAlignment = TextAlignment.Center,
            Padding = new Thickness(0,6,0,0), Background = Brushes.Transparent };
        Hint(grip, "Перетащите панель");
        grip.MouseLeftButtonDown += (_, __) => window.DragMove();
        top.Children.Add(grip);
        top.Children.Add(tools);
        AddTool(VideoAnnotationTool.Pen, "Перо", "Pencil");
        AddTool(VideoAnnotationTool.Arrow, "Стрелка", "Arrow");
        AddTool(VideoAnnotationTool.Line, "Линия", "Line");
        AddTool(VideoAnnotationTool.Rectangle, "Рамка", "Rectangle");
        AddTool(VideoAnnotationTool.Ellipse, "Овал", "Oval");
        AddTool(VideoAnnotationTool.Text, "Текст", "Text");
        AddTool(VideoAnnotationTool.Eraser, "Ластик — удалить пометку", null);
        top.Children.Add(new Separator { Style = Resource<Style>("VerticalPanelSeparatorStyle") });
        mode = Add(top, "InputMode", "Управлять экраном", Pointer(), () => setInput(!enabled));
        fold = Add(top, "Fold", "Свернуть", Glyph("\uE70E"), ToggleFold);
        Add(top, "ClosePanel", "Закрыть рисование", Icon("ScreenshotEditingActionWindowCloseImage"), close);

        divider.Background = Resource<Brush>("PanelButton.Checked.Background");
        root.Children.Add(divider);
        options.Margin = new Thickness(6,0,6,2);
        root.Children.Add(options);
        var colors = new[] { (Brushes.Red, "Красный"), (Brushes.Gold, "Жёлтый"), (Brushes.LimeGreen, "Зелёный"),
            (Brushes.DodgerBlue, "Синий"), (Brushes.Black, "Чёрный"), (Brushes.White, "Белый") };
        var swatches = new List<Border>();
        foreach (var (ink, label) in colors)
        {
            var ring = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13),
                BorderThickness = new Thickness(2), Padding = new Thickness(1),
                BorderBrush = ink == canvas.Ink ? Resource<Brush>("PanelButton.Checked.Color") : Brushes.Transparent,
                Child = new Ellipse { Fill = ink, Stroke = new SolidColorBrush(Color.FromArgb(45,0,0,0)) } };
            swatches.Add(ring);
            Add(options, "Ink" + swatches.Count, label, ring, () => {
                canvas.Ink = ink;
                foreach (var s in swatches) s.BorderBrush = Brushes.Transparent;
                ring.BorderBrush = Resource<Brush>("PanelButton.Checked.Color");
            }, 32);
        }
        var thickness = new Border { Width = 24, Height = canvas.Thickness, Background = Resource<Brush>("PanelButton.Normal.Color"),
            CornerRadius = new CornerRadius(6) };
        // Keep the preview in a fixed box so the button's Viewbox preserves line weight.
        var sample = new Grid { Width = 26, Height = 26 };
        sample.Children.Add(thickness);
        Add(options, "WidthPicker", "Толщина линии", sample, () =>
            Choose("Толщина", new[] { 2, 4, 6, 8, 12 }, (int)canvas.Thickness, " пкс",
                value => thickness.Height = canvas.Thickness = value));
        var duration = new TextBlock { Text = canvas.LifetimeSeconds + " с", FontSize = 14,
            Width = 40, TextAlignment = TextAlignment.Center, Foreground = Brushes.Black };
        Add(options, "LifetimePicker", "Время до исчезновения", duration, () =>
            Choose("Время", new[] { 1, 3, 5, 10, 30, 60, (int)canvas.LifetimeSeconds }.Distinct().OrderBy(x => x),
                (int)canvas.LifetimeSeconds, " с", value => {
                    duration.Text = value + " с";
                    canvas.LifetimeSeconds = value;
                    if (settings.Settings.VideoAnnotationLifetimeSeconds == value) return;
                    settings.Settings.VideoAnnotationLifetimeSeconds = value;
                    settings.SaveSettings();
                }), 54);
        var back = Icon("ScreenshotEditingDrawingWindowUndoNormalImage");
        var forward = Icon("ScreenshotEditingDrawingWindowUndoNormalImage");
        forward.LayoutTransform = new ScaleTransform(-1, 1);
        undo = Add(options, "Undo", "Отменить (Ctrl+Z)", back, canvas.Undo);
        redo = Add(options, "Redo", "Повторить (Ctrl+Y)", forward, canvas.Redo);
        clear = Add(options, "Clear", "Очистить пометки", Glyph("\uE74D"), canvas.ClearVisible);
        canvas.HistoryChanged += (_, __) => RefreshHistory();
        RefreshHistory();
        choices.HorizontalAlignment = HorizontalAlignment.Center;
        root.Children.Add(choices);
        root.Children.Add(text);
        text.TextChanged += (_, __) => canvas.AnnotationText = text.Text;
        text.PreviewKeyDown += (_, e) => {
            if (e.Key == Key.Enter) { e.Handled = true; setInput(true); }
        };
        Hint(text, "Введите текст и щёлкните на экране");
    }

    private void AddTool(VideoAnnotationTool tool, string name, string icon)
    {
        var button = new ToggleButton { Style = Resource<Style>("PanelToggleButtonStyle"), Name = tool.ToString(),
            Content = icon == null ? Glyph("\uE75C") : Icon("ScreenshotEditingDrawingWindow" + icon + "NormalImage"),
            Tag = icon == null ? Glyph("\uE75C", true) : Icon("ScreenshotEditingDrawingWindow" + icon + "CheckedImage") };
        Hint(button, name);
        button.Click += (_, __) => {
            canvas.Tool = tool;
            canvas.Cursor = tool == VideoAnnotationTool.Eraser ? Cursors.Cross : Cursors.Pen;
            choices.Children.Clear();
            text.Visibility = tool == VideoAnnotationTool.Text ? Visibility.Visible : Visibility.Collapsed;
            setInput(true);
            if (tool == VideoAnnotationTool.Text) { Window.GetWindow(this).Activate(); text.Focus(); text.SelectAll(); }
        };
        buttons.Add(tool, button);
        tools.Children.Add(button);
    }

    private void Choose(string label, IEnumerable<int> values, int current, string unit, Action<int> select)
    {
        bool hide = choices.Children.Count > 0 && Equals(choices.Tag, label);
        choices.Children.Clear();
        if (hide) return;
        choices.Tag = label;
        foreach (int value in values)
        {
            var caption = new TextBlock { Text = value + unit, FontSize = 13, Width = 39,
                TextAlignment = TextAlignment.Center, FontWeight = FontWeights.SemiBold,
                Foreground = Resource<Brush>(value == current ? "PanelButton.Checked.Color" : "PanelButton.Normal.Color") };
            Add(choices, "Choice" + value, label + " " + value + unit, caption,
                () => { select(value); choices.Children.Clear(); }, 52);
        }
    }

    private void RefreshHistory()
    {
        undo.IsEnabled = canvas.CanUndo;
        redo.IsEnabled = canvas.CanRedo;
        clear.IsEnabled = canvas.CompletedCount > 0;
        foreach (var button in new[] { undo, redo, clear }) button.Opacity = button.IsEnabled ? 1 : 0.3;
    }

    public void ShowInput(bool value)
    {
        enabled = value;
        foreach (var pair in buttons) pair.Value.IsChecked = value && pair.Key == canvas.Tool;
        mode.Content = value ? Pointer() : Icon("ScreenshotEditingDrawingWindowPencilCheckedImage");
        Hint(mode, value ? "Управлять экраном (Esc или правая кнопка)" : "Продолжить рисование");
    }

    private void ToggleFold()
    {
        collapsed = !collapsed;
        tools.Visibility = divider.Visibility = options.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        choices.Children.Clear();
        text.Visibility = !collapsed && canvas.Tool == VideoAnnotationTool.Text ? Visibility.Visible : Visibility.Collapsed;
        fold.Content = Glyph(collapsed ? "\uE70D" : "\uE70E");
        Hint(fold, collapsed ? "Развернуть" : "Свернуть");
    }
}
