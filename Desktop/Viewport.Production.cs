using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Doctor;

namespace Desktop;

public sealed partial class Viewport
{
    public bool FillMaterial { get; set; } = true;
    public bool Dimensions { get; set; } = true;
    public Metrics? ShapeMetrics { get; set; }
    static readonly Brush Stock = Ink("#295566"), DimensionInk = Ink("#92C7DD");

    void AddEdge(StreamGeometryContext path, Edge edge)
    {
        if (edge.Line)
        {
            path.LineTo(Screen(edge.B), true, false);
            return;
        }
        double radius = edge.Radius * zoom;
        var size = new Size(radius, radius);
        var direction = edge.Sweep > 0 ? SweepDirection.Counterclockwise : SweepDirection.Clockwise;
        // WPF treats an arc with coincident endpoints as empty.
        if (edge.Circle)
            path.ArcTo(Screen(edge.Point(.5)), size, 0, false, direction, true, false);
        path.ArcTo(Screen(edge.B), size, 0, !edge.Circle && Math.Abs(edge.Sweep) > Math.PI,
            direction, true, false);
    }

    void DrawMaterial(DrawingContext dc, Contour[] contours)
    {
        var shape = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var path = shape.Open())
        {
            foreach (var loop in contours)
            {
                if (loop.Path.Length == 0) return;
                path.BeginFigure(Screen(loop.Path[0].A), true, true);
                foreach (var edge in loop.Path) AddEdge(path, edge);
            }
        }
        shape.Freeze();
        dc.DrawGeometry(Stock, null, shape);
    }

    void DrawDimensions(DrawingContext dc, Box bounds)
    {
        var lower = Screen(new(bounds.L, bounds.B));
        var upper = Screen(new(bounds.R, bounds.T));
        var pen = new Pen(DimensionInk, 1);
        void Dimension(Point a, Point b, bool vertical, double length)
        {
            var dir = vertical ? new Vector(0, -1) : new Vector(1, 0);
            var normal = vertical ? new Vector(1, 0) : new Vector(0, 1);
            if (length <= 0 || (b - a).Length < 20) return;
            var start = a + normal * 30;
            var end = b + normal * 30;
            var mid = start + (end - start) * .5;
            if (mid.X < 0 || mid.X > ActualWidth || mid.Y < 0 || mid.Y > ActualHeight) return;
            dc.DrawLine(pen, start, end);
            foreach (var p in new[] { start, end })
            {
                dc.DrawLine(pen, p - normal * 24, p + normal * 6);
                var tick = (vertical ? dir + normal : dir - normal) * 4;
                dc.DrawLine(new Pen(DimensionInk, 1.5), p - tick, p + tick);
            }
            string label = ScaleMm is double s ? $"{length * s:0.####} мм" : $"{length:0.####} ед.";
            var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"), 13, DimensionInk, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            if (text.Width + 20 > (end - start).Length) mid += normal * 14;
            if (vertical) dc.PushTransform(new RotateTransform(-90, mid.X, mid.Y));
            var pos = new Point(mid.X - text.Width / 2, mid.Y - text.Height / 2);
            dc.DrawRoundedRectangle(Back, null, new Rect(pos.X - 6, pos.Y - 1, text.Width + 12, text.Height + 2), 4, 4);
            dc.DrawText(text, pos);
            if (vertical) dc.Pop();
        }
        var corner = new Point(upper.X, lower.Y);
        Dimension(lower, corner, false, bounds.Width);
        Dimension(corner, upper, true, bounds.Height);
    }
}
