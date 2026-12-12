using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Doctor;
using static System.Math;

namespace Desktop;

public sealed partial class Viewport : FrameworkElement
{
    public event Action<string>? Coordinates;
    public event Action<Entity?>? Pick;
    public readonly HashSet<string> Hidden = [];
    readonly DrawingVisual rulerOverlay = new();
    MeasureSnap? magnet;
    Entity[] objects = [];
    Point? pointer;
    P? hover;
    SnapPoint? snap;
    public bool SnapEnabled { get; private set; } = true;
    public bool Measuring { get; private set; }
    public P? StartMeasure { get; private set; }
    public P? EndMeasure { get; private set; }
    public Entity[] Ghost = [];
    public P[] RemovedVertices = [];
    internal void MarkOptimization(Preview? plan)
    {
        RemovedVertices = [];
        if (plan?.Changes.FirstOrDefault()?.Kind != ActionKind.Optimize) return;
        var ids = plan.Changes.SelectMany(c => c.Affected).ToHashSet();
        static IEnumerable<P> Endpoints(IEnumerable<Entity> entities) => entities.SelectMany(o => o.Edges)
            .Where(e => !e.Circle).SelectMany(e => new[] { e.A, e.B });
        RemovedVertices = Endpoints(Ghost).Except(Endpoints(Objects.Where(o => ids.Contains(o.Id)))).ToArray();
    }
    public P[] ReturnMarkers = [];
    public Entity[] Objects
    {
        get => objects;
        set
        {
            if (ReferenceEquals(objects, value)) return;
            objects = value;
            magnet = null;
            SetMeasuring(Measuring);
        }
    }
    public Issue[] Markers = [];
    public int[] Selected = [];
    SpanMeasurement? focusedSpan;
    public Issue? Focused
    {
        get;
        set
        {
            field = value;
            focusedSpan = value?.OverlapSpan;
        }
    }
    public Profile? Profile;
    P center;
    double zoom = 1;
    Point? drag;
    bool moved;
    public Viewport() => AddVisualChild(rulerOverlay);
    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) =>
        index == 0 ? rulerOverlay : throw new ArgumentOutOfRangeException(nameof(index));

    public void SetMeasuring(bool enabled)
    {
        Measuring = enabled;
        StartMeasure = EndMeasure = hover = null;
        pointer = null;
        snap = null;
        ResetSegmentMeasure();
        Cursor = enabled ? Cursors.Cross : Cursors.Arrow;
        Coordinates?.Invoke(enabled ? MeasureHint : "");
        DrawRuler();
    }

    public void ToggleSnap()
    {
        SnapEnabled = !SnapEnabled;
        RefreshPointer();
    }

    static bool Bypass => (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

    public void RefreshPointer()
    {
        if (Measuring && pointer is Point pos) TrackMeasure(pos, Bypass);
    }
    static SolidColorBrush Ink(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
    static readonly Brush Back = Ink("#101D2D"), Cut = Ink("#CBEDF5"), Mark = Ink("#E7B865"),
        Muted = Ink("#8596AE"), Active = Ink("#39E2CD"), Red = Ink("#FF8377"), Blue = Ink("#85ACFF");
    static readonly Pen GridPen = new(Ink("#1C3044"), 1), AxisPen = new(Ink("#2A465D"), 1);
    internal Point Screen(P p) => new(ActualWidth / 2 + (p.X - center.X) * zoom, ActualHeight / 2 - (p.Y - center.Y) * zoom);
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
    internal void Thumbnail(BatchItem? item)
    {
        Dimensions = false;
        Objects = item?.Review?.Current.State.Entities ?? [];
        Profile = item?.Review?.Profile;
        ShapeMetrics = item?.Check?.Metrics;
        if (ShapeMetrics?.Bounds is Box b)
            Frame(b, 10, 8);
        else
            InvalidateVisual();
    }
    void Frame(Box b, double horizontalMargin = 134, double verticalMargin = 152)
    {
        center = b.Center;
        if (!Dimensions)
        {
            horizontalMargin = Min(horizontalMargin, 36);
            verticalMargin = Min(verticalMargin, 36);
        }
        zoom = Clamp(Min(Max(1, ActualWidth - horizontalMargin) / Max(b.Width, 0.001), Max(1, ActualHeight - verticalMargin) / Max(b.Height, 0.001)), 1e-7, 1e8);
        RefreshPointer();
        InvalidateVisual();
    }
    internal Issue? RelatedOverlap(Issue issue)
    {
        if (issue.Code == "GEO-002") return issue;
        if (issue.Code is not ("GEO-006" or "GEO-007" or "GEO-010" or "GEO-015") ||
            issue.At is not P p || issue.Ids is not { } ids) return null;
        return Markers.FirstOrDefault(m => m.OverlapSpan is { } span &&
            ((span.From - p).Len() <= Edge.Eps || (span.To - p).Len() <= Edge.Eps) &&
            m.Ids?.Any(ids.Contains) == true);
    }
    internal void LocateChange(Change change)
    {
        var ids = change.Affected.ToHashSet();
        Selected = change.Affected;
        Box? bounds = null;
        var source = change.Kind == ActionKind.Mark ? Objects : Ghost;
        foreach (var o in source.Where(o => ids.Contains(o.Id)))
            foreach (var edge in o.Edges)
                bounds = bounds?.Union(edge.Bounds()) ?? edge.Bounds();
        if (bounds is Box box) Frame(box);
    }
    public void Locate(Issue issue)
    {
        Focused = issue;
        Selected = issue.Ids ?? [];
        if (issue.At is P p)
        {
            focusedSpan = RelatedOverlap(issue)?.OverlapSpan;
            double r;
            if (focusedSpan is { } overlap)
            {
                p = (overlap.From + overlap.To) * .5;
                r = overlap.Length * 1.5;
            }
            else if (issue.IsDfm && issue.Target is P end)
            {
                r = Max((end - p).Len() * 1.2, 1e-5);
                p = (end + p) * .5;
            }
            else if (issue.Target is P t)
                r = Max((t - p).Len() * 2, 1e-5);
            else if (issue.Code == "GEO-004" && issue.ValueMm is double length)
                r = length * 1.5 / (ScaleMm ?? 1);
            else
            {
                var area = Box.Of(p);
                foreach (var o in Objects.Where(o => Selected.Contains(o.Id)))
                    foreach (var e in o.Edges)
                        area = area.Union(e.Bounds());
                r = Max(0.01, Max(area.Width, area.Height) * .65);
                if (issue.Code is "GEO-003" or "GEO-006" or "GEO-007" or "GEO-008" or "GEO-010" or "GEO-015" or "DFM-005")
                    r = Min(r, 2.5 / (ScaleMm ?? 1));
            }
            Frame(Box.Of(p + new P(r, r)).Add(p - new P(r, r)));
        }
        InvalidateVisual();
    }
    public void Zoom(double factor, Point? at = null)
    {
        var mouse = at ?? new Point(ActualWidth / 2, ActualHeight / 2);
        var fixedPoint = World(mouse);
        zoom = Clamp(zoom * factor, 1e-7, 1e8);
        center += fixedPoint - World(mouse);
        RefreshPointer();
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
        if (Measuring)
        {
            TrackMeasure(e.GetPosition(this), Bypass, commit: true);
            return;
        }
        else
        {
            var p = World(e.GetPosition(this));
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
        if (Measuring) TrackMeasure(pos, Bypass);
        else ShowPosition(World(pos));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        pointer = null;
        hover = null;
        snap = null;
        ClearSegmentHover();
        if (Measuring) DrawRuler();
    }

    internal void TrackMeasure(Point position, bool bypass, bool commit = false)
    {
        if (!Measuring) return;
        pointer = position;
        var raw = World(position);
        if (Mode != MeasureMode.Distance)
        {
            TrackSegment(raw, commit);
            DrawRuler();
            return;
        }
        snap = SnapEnabled && !bypass
            ? (magnet ??= new MeasureSnap(Objects)).Find(raw, 10 / zoom, Hidden,
                EndMeasure == null ? StartMeasure : null)
            : null;
        var p = snap?.Point ?? raw;
        hover = p;
        if (commit)
        {
            if (StartMeasure == null || EndMeasure != null)
            {
                StartMeasure = p;
                EndMeasure = null;
            }
            else EndMeasure = p;
        }
        ShowPosition(p);
        DrawRuler();
    }

    public double? ScaleMm;
    string LengthText(double d) => ScaleMm is double scale ? $"{d * scale:0.######} мм" : $"{d:0.######} ед.";
    void ShowPosition(P p)
    {
        string text = $"X  {p.X:0.####}     Y  {p.Y:0.####}";
        if (Measuring && StartMeasure is P a)
        {
            double d = ((EndMeasure ?? p) - a).Len();
            text += "     ↔  " + LengthText(d);
            var delta = (EndMeasure ?? p) - a;
            text += $"     ΔX  {delta.X * (ScaleMm ?? 1):0.####}     ΔY  {delta.Y * (ScaleMm ?? 1):0.####}";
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
                            AddEdge(ctx, e);
                        }
                        shape.Freeze();
                        dc.DrawGeometry(null, pen, shape);
                    }
                }
            }
        }
        bool allCutsVisible = !Hidden.Any(layer => Profile?.Of(layer) == Role.Cut);
        if (FillMaterial && allCutsVisible && ShapeMetrics?.Nesting is { } contours)
            DrawMaterial(dc, contours);
        Draw(Objects, null);
        if (Dimensions && allCutsVisible && (ShapeMetrics?.CutBounds ?? ShapeMetrics?.Bounds) is Box extent)
            DrawDimensions(dc, extent);
        if (selected.Count > 0)
            Draw(Objects, new(Active, 3), true);
        if (Ghost.Length > 0)
            Draw(Ghost, new Pen(Red, 2) { DashStyle = DashStyles.Dash });
        foreach (var point in RemovedVertices)
        {
            var xy = Screen(point);
            if (rect.Contains(xy)) dc.DrawEllipse(Mark, new Pen(Back, 1), xy, 4, 4);
        }
        foreach (var corner in ReturnMarkers)
            dc.DrawEllipse(null, new(Mark, 2), Screen(corner), 10, 10);
        if (focusedSpan is { } span && Ghost.Length == 0 && Selected.Any(visibleIds.Contains))
        {
            var from = Screen(span.From);
            var to = Screen(span.To);
            dc.DrawLine(new(Mark, 5), from, to);
            dc.DrawEllipse(Mark, null, from, 5, 5);
            dc.DrawEllipse(Mark, null, to, 5, 5);
        }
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
        dc.Pop();
        DrawRuler();
    }

    // Mouse tracking only redraws this visual, not the entire DXF.
    void DrawRuler()
    {
        using var dc = rulerOverlay.RenderOpen();
        if (!Measuring || ActualWidth <= 0 || ActualHeight <= 0) return;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        void Label(string text, Point at, Brush color)
        {
            var caption = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 13, Back,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            double width = caption.Width + 16, height = caption.Height + 8;
            double x = Clamp(at.X, 2, Max(2, ActualWidth - width - 2));
            double y = Clamp(at.Y, 2, Max(2, ActualHeight - height - 2));
            dc.DrawRoundedRectangle(color, null, new Rect(x, y, width, height), 4, 4);
            dc.DrawText(caption, new Point(x + 8, y + 4));
        }
        if (Mode != MeasureMode.Distance)
        {
            DrawSegmentMeasure(dc, Label);
            dc.Pop();
            return;
        }
        if (StartMeasure is P first)
        {
            var a = Screen(first);
            dc.DrawEllipse(Active, null, a, 4, 4);
            if ((EndMeasure ?? hover) is P last && first != last)
            {
                var b = Screen(last);
                var line = new Pen(Active, 1.7);
                if (EndMeasure == null) line.DashStyle = DashStyles.Dash;
                dc.DrawLine(line, a, b);
                dc.DrawEllipse(Active, null, b, 4, 4);
                Label(LengthText((last - first).Len()), new((a.X + b.X) / 2 + 10, (a.Y + b.Y) / 2 + 12), Active);
            }
        }
        if (snap is SnapPoint target)
        {
            var p = Screen(target.Point);
            string name = target.Kind switch
            {
                SnapKind.Endpoint => "Вершина",
                SnapKind.Center => "Центр",
                SnapKind.Midpoint => "Середина",
                SnapKind.Intersection => "Пересечение",
                SnapKind.Quadrant => "Квадрант",
                SnapKind.Perpendicular => "Перпендикуляр",
                _ => "На объекте"
            };
            var pen = new Pen(Mark, 2);
            if (target.Kind == SnapKind.Endpoint)
                dc.DrawRectangle(null, pen, new Rect(p.X - 6, p.Y - 6, 12, 12));
            else dc.DrawEllipse(null, pen, p, 7, 7);
            dc.DrawLine(pen, new(p.X - 3, p.Y), new(p.X + 3, p.Y));
            dc.DrawLine(pen, new(p.X, p.Y - 3), new(p.X, p.Y + 3));
            Label(name, new(p.X + 13, p.Y - 36), Mark);
        }
        dc.Pop();
    }
}
