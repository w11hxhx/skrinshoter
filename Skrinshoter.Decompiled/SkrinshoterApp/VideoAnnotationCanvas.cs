using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SkrinshoterApp;

public enum VideoAnnotationTool { Pen, Arrow, Line, Rectangle, Ellipse, Text, Eraser }

public static class VideoAnnotationLifetime
{
    public static double Opacity(double ageSeconds, double lifetimeSeconds)
    {
        if (double.IsNaN(ageSeconds) || double.IsNaN(lifetimeSeconds) || lifetimeSeconds <= 0) return 0;
        if (ageSeconds >= lifetimeSeconds) return 0;
        return Math.Max(0, Math.Min(1, (lifetimeSeconds - ageSeconds) / Math.Min(0.3, lifetimeSeconds)));
    }
}

// The canvas is ordinary desktop content, so every monitor capture backend records
// its pixels. Only the separate toolbar opts out of capture.
public sealed class VideoAnnotationCanvas : Canvas
{
    private sealed class Mark { public UIElement Element; public double CompletedAt, Lifetime; public bool Expired; }
    private readonly List<Mark> marks = new List<Mark>();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private UIElement active;
    private Point start;
    private bool erasing, erased;
    private readonly List<Mark[]> undo = new List<Mark[]>();
    private readonly List<Mark[]> redo = new List<Mark[]>();
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public event EventHandler HistoryChanged;

    private void SaveBeforeChange()
    {
        if (undo.Count >= 32) undo.RemoveAt(0);
        undo.Add(marks.ToArray());
        redo.Clear();
    }

    public void Undo() => Restore(undo, redo);
    public void Redo() => Restore(redo, undo);

    private void Restore(List<Mark[]> source, List<Mark[]> destination)
    {
        CancelStroke();
        if (source.Count == 0) return;
        destination.Add(marks.ToArray());
        var snapshot = source[source.Count - 1];
        source.RemoveAt(source.Count - 1);
        var visible = new HashSet<Mark>(marks);
        marks.Clear();
        Children.Clear();
        foreach (var mark in snapshot)
        {
            if (mark.Expired) continue;
            if (!visible.Contains(mark))
            {
                mark.CompletedAt = clock.Elapsed.TotalSeconds;
                mark.Element.Opacity = 1;
            }
            marks.Add(mark);
            Children.Add(mark.Element);
        }
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearVisible()
    {
        CancelStroke();
        if (marks.Count == 0) return;
        SaveBeforeChange();
        marks.Clear();
        Children.Clear();
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Erase(Point point)
    {
        for (int i = marks.Count - 1; i >= 0; i--)
        {
            var element = marks[i].Element;
            var local = TranslatePoint(point, element);
            if (element is Shape shape)
            {
                var bounds = shape.RenderedGeometry.Bounds;
                bounds.Inflate(6 + shape.StrokeThickness / 2, 6 + shape.StrokeThickness / 2);
                if (!bounds.Contains(local)) continue;
                var pen = new Pen(Brushes.Black, shape.StrokeThickness + 10)
                    { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                if (!shape.RenderedGeometry.StrokeContains(pen, local)) continue;
            }
            else if (!new Rect(element.RenderSize).Contains(local)) continue;
            if (!erased) SaveBeforeChange();
            erased = true;
            Children.Remove(element);
            marks.RemoveAt(i);
            HistoryChanged?.Invoke(this, EventArgs.Empty);
            break;
        }
    }
    public VideoAnnotationTool Tool { get; set; } = VideoAnnotationTool.Pen;
    public Brush Ink { get; set; } = Brushes.Red;
    public double Thickness { get; set; } = 4;
    public double LifetimeSeconds { get; set; } = 3;
    public string AnnotationText { get; set; } = "Текст";
    public int CompletedCount => marks.Count;
    public bool HasActiveStroke => active != null || erasing;

    public VideoAnnotationCanvas()
    {
        ClipToBounds = true;
        Cursor = Cursors.Pen;
        LostMouseCapture += (_, __) => CancelStroke();
    }
    public void BeginStroke(Point point)
    {
        CancelStroke();
        start = point;
        if (Tool == VideoAnnotationTool.Eraser)
        {
            erasing = true;
            erased = false;
            Erase(point);
            return;
        }
        if (Tool == VideoAnnotationTool.Text)
        {
            if (string.IsNullOrWhiteSpace(AnnotationText)) return;
            active = new TextBlock { Text = AnnotationText, Foreground = Ink, FontSize = 24,
                FontWeight = FontWeights.SemiBold, IsHitTestVisible = false };
            SetLeft(active, point.X); SetTop(active, point.Y);
        }
        else if (Tool == VideoAnnotationTool.Pen)
            active = new Polyline { Points = new PointCollection { point, point }, Stroke = Ink,
                StrokeThickness = Thickness, StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
        else if (Tool == VideoAnnotationTool.Line || Tool == VideoAnnotationTool.Arrow)
            active = new System.Windows.Shapes.Path { Stroke = Ink, StrokeThickness = Thickness,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false };
        else
        {
            Shape shape = Tool == VideoAnnotationTool.Rectangle ? (Shape)new Rectangle() : new Ellipse();
            shape.Stroke = Ink; shape.StrokeThickness = Thickness; shape.IsHitTestVisible = false;
            active = shape;
        }
        Children.Add(active);
        UpdateStroke(point);
        if (Tool == VideoAnnotationTool.Text) CompleteStroke();
    }
    public void UpdateStroke(Point point)
    {
        if (erasing)
        {
            // Interpolate fast drags so a thin line between mouse events is not skipped.
            var delta = point - start;
            int samples = Math.Min(128, (int)Math.Ceiling(delta.Length / 6));
            for (int i = 1; i <= samples && marks.Count != 0; i++) Erase(start + delta * (i / (double)samples));
            start = point;
            return;
        }
        if (active == null) return;
        if (active is Polyline pen)
        {
            if (pen.Points.Count < 5000 && (point - pen.Points[pen.Points.Count - 1]).Length >= 0.75) pen.Points.Add(point);
        }
        else if (active is System.Windows.Shapes.Path path)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(start, false, false); context.LineTo(point, true, false);
                Vector direction = point - start;
                if (Tool == VideoAnnotationTool.Arrow && direction.Length > 0.5)
                {
                    direction.Normalize(); Vector side = new Vector(-direction.Y, direction.X);
                    double head = Math.Max(12, Thickness * 3);
                    context.BeginFigure(point - direction * head + side * head * 0.5, false, false);
                    context.LineTo(point, true, false);
                    context.LineTo(point - direction * head - side * head * 0.5, true, false);
                }
            }
            geometry.Freeze(); path.Data = geometry;
        }
        else if (active is Shape shape)
        {
            SetLeft(shape, Math.Min(start.X, point.X)); SetTop(shape, Math.Min(start.Y, point.Y));
            shape.Width = Math.Abs(point.X - start.X); shape.Height = Math.Abs(point.Y - start.Y);
        }
    }
    public void CompleteStroke()
    {
        erasing = false;
        if (active == null) return;
        SaveBeforeChange();
        if (marks.Count >= 200) { Children.Remove(marks[0].Element); marks.RemoveAt(0); }
        marks.Add(new Mark { Element = active, CompletedAt = clock.Elapsed.TotalSeconds,
            Lifetime = Math.Max(0.5, Math.Min(60, LifetimeSeconds)) });
        active = null;
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }
    public void CancelStroke()
    {
        erasing = false;
        if (active != null) Children.Remove(active);
        active = null;
    }
    public void ClearAll()
    {
        CancelStroke();
        undo.Clear();
        redo.Clear();
        marks.Clear();
        Children.Clear();
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }
    public void Advance()
    {
        if (marks.Count == 0) return;
        bool expired = false;
        double now = clock.Elapsed.TotalSeconds;
        for (int i = marks.Count - 1; i >= 0; i--)
        {
            double opacity = VideoAnnotationLifetime.Opacity(now - marks[i].CompletedAt, marks[i].Lifetime);
            if (marks[i].Element.Opacity != opacity) marks[i].Element.Opacity = opacity;
            if (opacity <= 0)
            {
                marks[i].Expired = expired = true;
                Children.Remove(marks[i].Element);
                marks.RemoveAt(i);
            }
        }
        if (expired)
        {
            // A timed-out stroke must not be resurrected by unrelated edits.
            Prune(undo);
            Prune(redo);
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    private void Prune(List<Mark[]> history)
    {
        for (int i = history.Count - 1; i >= 0; i--)
        {
            var snapshot = Array.FindAll(history[i], m => !m.Expired);
            IReadOnlyList<Mark> next = i == history.Count - 1 ? marks : history[i + 1];
            int j = 0;
            while (j < snapshot.Length && j < next.Count && snapshot[j] == next[j]) j++;
            if (j == snapshot.Length && j == next.Count) history.RemoveAt(i);
            else history[i] = snapshot;
        }
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        BeginStroke(e.GetPosition(this));
        if (HasActiveStroke) CaptureMouse();
        e.Handled = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured) UpdateStroke(e.GetPosition(this));
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) { UpdateStroke(e.GetPosition(this)); CompleteStroke(); ReleaseMouseCapture(); e.Handled = true; }
    }
}
