using System.Windows;
using System.Windows.Media;
using Doctor;
using Hit = Doctor.MeasureSnap.SegmentHit;

namespace Desktop;

public sealed partial class Viewport
{
    public MeasureMode Mode { get; set; }
    Hit? firstEdge, nextEdge;
    SpanMeasurement? span;
    string? annotation;
    P labelAt;
    bool locked;

    string MeasureHint => Mode switch
    {
        MeasureMode.Diameter => "Выберите окружность или дугу для измерения диаметра",
        MeasureMode.Radius => "Выберите окружность или дугу для измерения радиуса",
        MeasureMode.Angle => firstEdge == null ? "Выберите первый отрезок" : "Выберите второй отрезок",
        MeasureMode.Gap => firstEdge == null ? "Выберите первый сегмент" : "Выберите второй сегмент",
        _ => "Укажите две точки  •  Shift — без привязки"
    };

    void ResetSegmentMeasure()
    {
        firstEdge = null;
        locked = false;
        ClearSegmentHover();
    }

    void ClearSegmentHover()
    {
        if (locked) return;
        nextEdge = null;
        span = null;
        annotation = null;
    }

    void TrackSegment(P cursor, bool commit)
    {
        if (locked && !commit) return;
        if (locked) ResetSegmentMeasure();
        ClearSegmentHover();
        var index = magnet ??= new MeasureSnap(Objects);
        nextEdge = index.PickSegment(cursor, 10 / zoom, Hidden, Mode, firstEdge?.Index ?? -1);
        if (nextEdge is Hit picked)
        {
            var edge = picked.Edge;
            if (Mode is MeasureMode.Diameter or MeasureMode.Radius)
            {
                bool diameter = Mode == MeasureMode.Diameter;
                span = Measurements.Radial(edge, cursor, diameter);
                annotation = (diameter ? "Ø " : "R ") + LengthText(edge.Radius * (diameter ? 2 : 1));
                labelAt = (span.Value.From + span.Value.To) * .5;
            }
            else if (firstEdge is Hit first)
            {
                var gap = Measurements.Gap(first.Edge, edge);
                labelAt = (gap.From + gap.To) * .5;
                if (Mode == MeasureMode.Angle)
                {
                    double degrees = Measurements.AngleDegrees(first.Edge, edge);
                    annotation = $"∠ {degrees:0.####}°";
                }
                else
                {
                    span = gap;
                    annotation = "Зазор  " + LengthText(gap.Length);
                }
            }
            else if (commit)
            {
                firstEdge = picked;
                nextEdge = null;
            }
            locked = commit && annotation != null;
        }
        Coordinates?.Invoke(annotation == null ? MeasureHint :
            annotation + (locked ? "    •    Щёлкните для нового замера" : "    •    Щёлкните для фиксации"));
    }

    void DrawSegmentMeasure(DrawingContext dc, Action<string, Point, Brush> label)
    {
        void Highlight(Hit hit, Brush color)
        {
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(Screen(hit.Edge.A), false, false);
                AddEdge(ctx, hit.Edge);
            }
            geometry.Freeze();
            dc.DrawGeometry(null, new Pen(color, 3), geometry);
        }
        if (firstEdge is Hit a) Highlight(a, Active);
        if (nextEdge is Hit b) Highlight(b, Mark);
        if (span is SpanMeasurement line)
        {
            var from = Screen(line.From);
            var to = Screen(line.To);
            dc.DrawLine(new Pen(Active, 2), from, to);
            dc.DrawEllipse(Active, null, from, 4, 4);
            dc.DrawEllipse(Active, null, to, 4, 4);
        }
        if (annotation != null) label(annotation, Screen(labelAt) + new Vector(12, 12), Active);
    }
}
