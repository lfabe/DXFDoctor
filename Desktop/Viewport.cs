using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Doctor;
using static System.Math;

namespace Desktop;

public sealed class Viewport : FrameworkElement
{
    public event Action<string>? Coordinates;
    public event Action<Entity?>? Pick;
    public readonly HashSet<string> Hidden = [];
    public bool Measuring;
    public P? StartMeasure, EndMeasure;
    public Entity[] Objects = [], Ghost = [];
    public Issue[] Markers = [];
    public int[] Selected = [];
    public Issue? Focused;
    public Profile? Profile;
    P center;
    double zoom = 1;
    Point? drag;
    bool moved;
    static SolidColorBrush Ink(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
    static readonly Brush Back = Ink("#101D2D"), Cut = Ink("#CBEDF5"), Mark = Ink("#E7B865"),
        Muted = Ink("#8596AE"), Active = Ink("#39E2CD"), Red = Ink("#FF8377"), Blue = Ink("#85ACFF");
    static readonly Pen GridPen = new(Ink("#1C3044"), 1), AxisPen = new(Ink("#2A465D"), 1);
    Point Screen(P p) => new(ActualWidth / 2 + (p.X - center.X) * zoom, ActualHeight / 2 - (p.Y - center.Y) * zoom);
    P World(Point p) => center + new P(p.X - ActualWidth / 2, ActualHeight / 2 - p.Y) * (1 / zoom);
    public void Fit()
    {
        Box? b = null;
        foreach (var o in Objects)
        if (!Hidden.Contains(o.Layer))
        foreach (var e in o.Edges)
            b = b?.Union(e.Bounds()) ?? e.Bounds();
        if (b != null)
            Frame(b.Value);
        else
            InvalidateVisual();
    }
    void Frame(Box b)
    {
        center = b.Center;
        zoom = Clamp(Min(Max(1, ActualWidth - 110) / Max(b.Width, 0.001), Max(1, ActualHeight - 130) / Max(b.Height, 0.001)), 1e-7, 1e8);
        InvalidateVisual();
    }
    public void Locate(Issue issue)
    {
        Focused = issue;
        Selected = issue.Ids ?? [];
        if (issue.At is P p)
        {
            var area = Box.Of(p);
            if (issue.Target is P t)
            {
                var d = Max((t - p).Len() * 2, 1e-5);
                area = area.Add(p + new P(d, d)).Add(p - new P(d, d));
            }
            else
            {
                foreach (var o in Objects.Where(o => Selected.Contains(o.Id)))
                    foreach (var e in o.Edges)
                        area = area.Union(e.Bounds());
                var r = Max(0.01, Max(area.Width, area.Height) * .65);
                area = Box.Of(p + new P(r, r)).Add(p - new P(r, r));
            }
            Frame(area);
        }
        InvalidateVisual();
    }
    public void Zoom(double factor, Point? at = null)
    {
        var mouse = at ?? new Point(ActualWidth / 2, ActualHeight / 2);
        var fixedPoint = World(mouse);
        zoom = Clamp(zoom * factor, 1e-7, 1e8);
        center += fixedPoint - World(mouse);
        InvalidateVisual();
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e) => Zoom(Pow(1.22, e.Delta / 120.0), e.GetPosition(this));
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        if (e.ClickCount == 2 && !Measuring)
        {
            Fit();
            return;
        }
        drag = e.GetPosition(this);
        moved = false;
        CaptureMouse();
    }
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (drag == null)
            return;
        drag = null;
        ReleaseMouseCapture();
        if (moved || e.ChangedButton != MouseButton.Left)
            return;
        var p = World(e.GetPosition(this));
        if (Measuring)
        {
            if (StartMeasure == null || EndMeasure != null)
            {
                StartMeasure = p;
                EndMeasure = null;
            }
            else
                EndMeasure = p;
            ShowPosition(p);
        }
        else
        {
            double min = 9 / zoom;
            Entity? selected = null;
            foreach (var o in Objects)
            if (!Hidden.Contains(o.Layer))
            foreach (var edge in o.Edges)
            {
                var d = edge.Distance(p);
                if (d < min)
                {
                    min = d;
                    selected = o;
                }
            }
            Pick?.Invoke(selected);
        }
        InvalidateVisual();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (drag is Point prev && IsMouseCaptured && (moved || (pos - prev).Length > 3))
        {
            moved = true;
            center += World(prev) - World(pos);
            drag = pos;
            InvalidateVisual();
        }
        ShowPosition(World(pos));
    }
    public double? ScaleMm;
    void ShowPosition(P p)
    {
        string text = $"X  {p.X:0.####}     Y  {p.Y:0.####}";
        if (Measuring && StartMeasure is P a)
        {
            double d = ((EndMeasure ?? p) - a).Len();
            text += ScaleMm is double s ? $"     ↔  {d * s:0.######} мм" : $"     ↔  {d:0.######} ед.";
        }
        Coordinates?.Invoke(text);
    }
    protected override void OnRender(DrawingContext dc)
    {
        var rect = new Rect(RenderSize);
        dc.DrawRectangle(Back, null, rect);
        dc.PushClip(new RectangleGeometry(rect));
        var step = Pow(10, Floor(Log10(90 / zoom))) * zoom;
        if (step < 18)
            step *= 5;
        else if (step < 35)
            step *= 2;
        var origin = Screen(default);
        for (double x = origin.X % step; x < ActualWidth; x += step)
            dc.DrawLine(GridPen, new(Floor(x) + .5, 0), new(Floor(x) + .5, ActualHeight));
        for (double y = origin.Y % step; y < ActualHeight; y += step)
            dc.DrawLine(GridPen, new(0, Floor(y) + .5), new(ActualWidth, Floor(y) + .5));
        dc.DrawLine(AxisPen, new(origin.X, 0), new(origin.X, ActualHeight));
        dc.DrawLine(AxisPen, new(0, origin.Y), new(ActualWidth, origin.Y));
        var visible = Box.Of(World(new(0, 0))).Add(World(new(ActualWidth, ActualHeight)));
        var selected = Selected.ToHashSet();
        var visibleIds = new HashSet<int>();
        var colors = new Dictionary<Role, Pen>{{Role.Cut,new(Cut,1.65)},{Role.Engrave,new(Mark,1.6)},
            {Role.Construction,new(Muted,1)},{Role.Unassigned,new(Blue,1.5)}};
        void Draw(Entity[] objects, Pen? special, bool highlight = false)
        {
            foreach (var o in objects)
            {
                if (Hidden.Contains(o.Layer) || highlight && !selected.Contains(o.Id))
                    continue;
                visibleIds.Add(o.Id);
                var pen = special ?? colors[Profile?.Of(o.Layer) ?? Role.Unassigned];
                foreach (var e in o.Edges)
                {
                    if (!visible.Overlaps(e.Bounds(), 2 / zoom))
                        continue;
                    var a = Screen(e.A);
                    var b = Screen(e.B);
                    var r = e.Radius * zoom;
                    if (e.Line)
                        dc.DrawLine(pen, a, b);
                    else if (e.Circle)
                        dc.DrawEllipse(null, pen, Screen(e.C), r, r);
                    else
                    {
                        var shape = new StreamGeometry();
                        using (var ctx = shape.Open())
                        {
                            ctx.BeginFigure(a, false, false);
                            ctx.ArcTo(b, new(r, r), 0, Abs(e.Sweep) > PI,
                                e.Sweep > 0 ? SweepDirection.Counterclockwise : SweepDirection.Clockwise, true, false);
                        }
                        shape.Freeze();
                        dc.DrawGeometry(null, pen, shape);
                    }
                }
            }
        }
        Draw(Objects, null);
        if (selected.Count > 0)
            Draw(Objects, new(Active, 3), true);
        if (Ghost.Length > 0)
            Draw(Ghost, new Pen(Red, 2) { DashStyle = DashStyles.Dash });
        foreach (var m in Markers)
        {
            if (m.At is not P p || m.Ids != null && !m.Ids.Any(visibleIds.Contains))
                continue;
            var a = Screen(p);
            if (!rect.Contains(a))
                continue;
            var color = m.Level switch
            {
                Level.Error => Red,
                Level.Warning => Mark,
                _ => Blue
            };
            var pen = new Pen(color, 2);
            if (m.Level == Level.Warning)
                dc.DrawRectangle(Back, pen, new(a.X - 5, a.Y - 5, 10, 10));
            else
                dc.DrawEllipse(Back, pen, a, 6, 6);
            dc.DrawLine(pen, new(a.X - 2, a.Y), new(a.X + 2, a.Y));
            if (m.Level == Level.Error)
                dc.DrawLine(pen, new(a.X, a.Y - 2), new(a.X, a.Y + 2));
        }
        if (Focused?.At is P focus)
        {
            dc.DrawEllipse(null, new(Active, 2), Screen(focus), 13, 13);
            if (Focused.Target is P to)
            {
                dc.DrawLine(new Pen(Mark, 2) { DashStyle = DashStyles.Dot }, Screen(focus), Screen(to));
                dc.DrawEllipse(Mark, null, Screen(to), 4, 4);
            }
        }
        if (Measuring && StartMeasure is P first)
        {
            dc.DrawEllipse(Active, null, Screen(first), 4, 4);
            if (EndMeasure is P last)
            {
                dc.DrawEllipse(Active, null, Screen(last), 4, 4);
                dc.DrawLine(new(Active, 1.5), Screen(first), Screen(last));
            }
        }
        dc.Pop();
    }
}
