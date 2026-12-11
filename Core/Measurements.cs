using static System.Math;

namespace Doctor;

public enum MeasureMode { Distance, Diameter, Radius, Angle, Gap }

public readonly record struct SpanMeasurement(P From, P To)
{
    public double Length => (To - From).Len();
}

public static class Measurements
{
    public static double AngleDegrees(Edge a, Edge b)
    {
        if (!a.Line || !b.Line || a.Length <= Edge.Eps || b.Length <= Edge.Eps)
            throw new ArgumentException("Выберите два ненулевых прямых отрезка.");
        var u = a.B - a.A;
        var v = b.B - b.A;
        return Atan2(Abs(u.Cross(v)), Abs(u.Dot(v))) * 180 / PI;
    }

    public static SpanMeasurement Radial(Edge arc, P cursor, bool diameter)
    {
        if (arc.Line) throw new ArgumentException("Выберите окружность или дугу.");
        var point = Nearest(arc, cursor);
        return new(diameter ? arc.C * 2 - point : arc.C, point);
    }

    static P Nearest(Edge e, P p)
    {
        if (e.Line)
        {
            var d = e.B - e.A;
            return d.Dot(d) == 0 ? e.A : e.Point(Clamp((p - e.A).Dot(d) / d.Dot(d), 0, 1));
        }
        var v = p - e.C;
        if (v.Len() > 0)
        {
            var q = e.C + v * (e.Radius / v.Len());
            if (e.OnArc(q)) return q;
        }
        return (p - e.A).Len() <= (p - e.B).Len() ? e.A : e.B;
    }

    // A nonzero minimum occurs at an endpoint or along a common normal.
    // Limit every candidate to the actual segments, including signed bulge arcs.
    public static SpanMeasurement Gap(Edge a, Edge b)
    {
        if (a.Length <= Edge.Eps || b.Length <= Edge.Eps)
            throw new ArgumentException("Выберите два невырожденных сегмента.");
        foreach (var hit in a.Hits(b)) return new(hit.Point, hit.Point);
        var best = new SpanMeasurement(a.A, Nearest(b, a.A));
        void Consider(P x, P y)
        {
            if ((x - y).Len() < best.Length) best = new(x, y);
        }
        Consider(a.B, Nearest(b, a.B));
        Consider(Nearest(a, b.A), b.A);
        Consider(Nearest(a, b.B), b.B);
        if (a.Line && b.Line) return best;
        if (a.Line || b.Line)
        {
            var line = a.Line ? a : b;
            var arc = a.Line ? b : a;
            var normal = (line.B - line.A).Left() * (arc.Radius / line.Length);
            void Candidate(P p)
            {
                if (!arc.OnArc(p)) return;
                var foot = Nearest(line, p);
                if (a.Line) Consider(foot, p);
                else Consider(p, foot);
            }
            Candidate(arc.C + normal);
            Candidate(arc.C - normal);
        }
        else
        {
            var delta = b.C - a.C;
            if (delta.Len() == 0) return best;
            var axis = delta * (1 / delta.Len());
            for (int i = -1; i <= 1; i += 2)
            for (int j = -1; j <= 1; j += 2)
            {
                var p = a.C + axis * (a.Radius * i);
                var q = b.C + axis * (b.Radius * j);
                if (a.OnArc(p) && b.OnArc(q)) Consider(p, q);
            }
        }
        return best;
    }
}
