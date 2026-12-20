using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SkrinshoterApp;

public enum VideoAnnotationTool { Pen, Arrow, Line, Rectangle, Ellipse, Text }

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
    private sealed class Mark { public UIElement Element; public double CompletedAt, Lifetime; }
    private readonly List<Mark> marks = new List<Mark>();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private UIElement active;
    private Point start;
    public VideoAnnotationTool Tool { get; set; } = VideoAnnotationTool.Pen;
    public Brush Ink { get; set; } = Brushes.Red;
    public double Thickness { get; set; } = 4;
    public double LifetimeSeconds { get; set; } = 3;
    public string AnnotationText { get; set; } = "Текст";
    public int CompletedCount => marks.Count;
    public bool HasActiveStroke => active != null;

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
        if (active == null) return;
        if (marks.Count >= 200) { Children.Remove(marks[0].Element); marks.RemoveAt(0); }
        marks.Add(new Mark { Element = active, CompletedAt = clock.Elapsed.TotalSeconds,
            Lifetime = Math.Max(0.5, Math.Min(60, LifetimeSeconds)) });
        active = null;
    }
    public void CancelStroke() { if (active != null) Children.Remove(active); active = null; }
    public void ClearAll() { active = null; marks.Clear(); Children.Clear(); }
    public void Advance()
    {
        double now = clock.Elapsed.TotalSeconds;
        for (int i = marks.Count - 1; i >= 0; i--)
        {
            double opacity = VideoAnnotationLifetime.Opacity(now - marks[i].CompletedAt, marks[i].Lifetime);
            marks[i].Element.Opacity = opacity;
            if (opacity <= 0) { Children.Remove(marks[i].Element); marks.RemoveAt(i); }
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
