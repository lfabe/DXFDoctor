using static System.Math;

namespace Doctor;

public static class Dfm
{
    readonly record struct Side(int Loop, int Index, int Id, Edge Edge);
    static P Tangent(Edge e, P point) => e.Line ? (e.B - e.A) * (1 / e.Length)
        : (point - e.C).Left() * (Sign(e.Sweep) / e.Radius);

    public static Result Check(Result original, DfmProfile? rules, double? scale, CancellationToken ct = default)
    {
        if (rules == null && !original.Issues.Any(i => i.IsDfm)) return original;
        var issues = original.Issues.Where(i => !i.IsDfm).ToList();
        if (rules == null) return original with { Issues = issues.ToArray() };
        rules.Validate();
        ct.ThrowIfCancellationRequested();
        var m = original.Metrics;
        var warnings = new List<Issue>();
        void Add(Issue issue)
        {
            if (warnings.Count >= 10000) throw new InvalidDataException("Слишком много предупреждений DFM.");
            warnings.Add(issue);
        }
        if (scale is not double mm || original.Incomplete || m.CutBounds is not Box bounds)
            Add(new("DFM-000", Level.Warning, "Уточните единицы, слои и полноту чтения DXF"));
        else
        {
            double eps = Edge.Eps * mm;
            double w = bounds.Width * mm, h = bounds.Height * mm;
            bool Over(double value, double max) => max > 0 && value > max + eps;
            if (!rules.Rotate || rules.MaxWidth == 0 || rules.MaxHeight == 0 || Over(h, rules.MaxWidth) || Over(w, rules.MaxHeight))
            {
                if (Over(w, rules.MaxWidth))
                    Add(new("DFM-006", Level.Warning, "Превышена ширина рабочего поля",
                        new(bounds.L, bounds.B), null, w, rules.MaxWidth, Target: new(bounds.R, bounds.B)));
                if (Over(h, rules.MaxHeight))
                    Add(new("DFM-006", Level.Warning, "Превышена высота рабочего поля",
                        new(bounds.L, bounds.B), null, h, rules.MaxHeight, Target: new(bounds.L, bounds.T)));
            }
            if (m.HasCutSpline)
                Add(new("DFM-000", Level.Warning, "SPLINE: DFM по хордам не подтверждает радиусы, углы и точные зазоры."));
            var loops = m.Nesting;
            if (loops == null)
            {
                if (rules.Hole + rules.Slot + rules.Web + rules.EdgeClearance + rules.Angle + rules.InsideRadius + rules.Kerf > 0)
                    Add(new("DFM-000", Level.Warning, "Не удалось определить замкнутые контуры и их вложенность"));
            }
            else
            {
                try { Inspect(loops, rules, mm, Add, ct); }
                catch (InvalidDataException)
                {
                    warnings.Add(new("DFM-000", Level.Warning, "Достигнут предел анализа DFM. Уменьшите пороги или разделите файл."));
                }
            }
        }
        issues.AddRange(warnings.OrderBy(i => i.Code, StringComparer.Ordinal));
        return original with { Issues = issues.ToArray() };
    }

    static void Inspect(Contour[] loops, DfmProfile p, double mm, Action<Issue> add, CancellationToken ct)
    {
        var sides = new List<Side>();
        var round = new bool[loops.Length];
        double eps = Edge.Eps * mm;
        void Distance(string code, string text, SpanMeasurement span, int[] ids, double limit)
        {
            var value = span.Length * mm;
            if (value + eps < limit)
                add(new(code, Level.Warning, text, span.From, ids, value, limit, Target: span.To));
        }

        for (int c = 0; c < loops.Length; c++)
        {
            ct.ThrowIfCancellationRequested();
            var loop = loops[c];
            var edges = loop.Path;
            var first = edges[0];
            round[c] = first.Circle || !first.Line && edges.All(e => !e.Line && (e.C - first.C).Len() <= Edge.Eps &&
                Abs(e.Radius - first.Radius) <= Edge.Eps && Sign(e.Sweep) == Sign(first.Sweep)) &&
                Abs(edges.Sum(e => Abs(e.Sweep)) - Tau) * first.Radius <= Edge.Eps;
            if (round[c] && loop.Depth % 2 == 1)
            {
                var r = new P(first.Radius, 0);
                var diameter = new SpanMeasurement(first.C - r, first.C + r);
                Distance("DFM-001", "Малый диаметр отверстия", diameter, loop.Objects, p.Hole);
                Distance("DFM-008", "Диаметр меньше ширины реза", diameter, loop.Objects, p.Kerf);
            }
            for (int i = 0; i < edges.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var e = edges[i];
                int id = loop.PathIds[i];
                sides.Add(new(c, i, id, e));
                if (round[c]) continue;
                if (!e.Line && (e.Sweep > 0) != loop.MaterialLeft)
                {
                    var radius = new SpanMeasurement(e.C, e.Point(.5));
                    Distance("DFM-007", "Малый внутренний радиус", radius, [id], p.InsideRadius);
                    Distance("DFM-008", "Радиус меньше половины ширины реза", radius, [id], p.Kerf * .5);
                }
                if (p.Angle == 0) continue;
                int next = (i + 1) % edges.Length;
                var incoming = Tangent(e, e.B);
                var outgoing = Tangent(edges[next], edges[next].A);
                double turn = Atan2(Abs(incoming.Cross(outgoing)), incoming.Dot(outgoing)) * 180 / PI;
                double angle = 180 - turn;
                if (angle + 1e-7 < p.Angle)
                    add(new Issue("DFM-005", Level.Warning, "Острый угол", e.B, [id, loop.PathIds[next]])
                        { AngleDegrees = angle, MinAngleDegrees = p.Angle });
            }
        }

        double search = Max(Max(p.Web, p.EdgeClearance), Max(p.Kerf, p.Slot));
        if (search <= 0) return;
        var closest = new Dictionary<(int A, int B), (int I, int J, SpanMeasurement Span)>();
        var boxes = sides.Select(s => s.Edge.Bounds()).ToArray();
        long budget = 5_000_000;
        // An intervening cutout splits a span into distinct walls.
        bool Blocked(int i, int j, SpanMeasurement span)
        {
            var bridge = new Edge(span.From, span.To);
            var box = bridge.Bounds();
            for (int k = 0; k < sides.Count; k++)
            {
                if ((k & 1023) == 0) ct.ThrowIfCancellationRequested();
                if (--budget < 0) throw new InvalidDataException();
                if (k == i || k == j || !box.Overlaps(boxes[k], Edge.Eps)) continue;
                if (bridge.Hits(sides[k].Edge).Any(hit => !bridge.End(hit.Point))) return true;
            }
            return false;
        }
        foreach (var (i, j) in Inspector.Pairs(boxes, search / mm, ct))
        {
            if (--budget < 0) throw new InvalidDataException();
            var a = sides[i];
            var b = sides[j];
            var loop = loops[a.Loop];
            if (a.Loop != b.Loop)
            {
                var other = loops[b.Loop];
                // Only boundaries on the same piece of material form a wall.
                bool holes = loop.Depth % 2 == 1 && other.Depth == loop.Depth && loop.Parent == other.Parent;
                bool rim = loop.Depth % 2 == 1 && loop.Parent == b.Loop ||
                           other.Depth % 2 == 1 && other.Parent == a.Loop;
                if (!holes && !rim) continue;
                double limit = holes ? p.Web : p.EdgeClearance;
                if (limit == 0) continue;
                var key = (a.Loop, b.Loop);
                var gap = Measurements.Gap(a.Edge, b.Edge);
                if (gap.Length * mm + eps >= limit) continue;
                if (!closest.TryGetValue(key, out var old) || gap.Length < old.Span.Length)
                    closest[key] = (i, j, gap);
                if (closest.Count > 10000) throw new InvalidDataException();
                continue;
            }
            int separation = b.Index - a.Index;
            if (p.Web + p.Slot + p.Kerf == 0 || round[a.Loop] || separation == 1 || separation == loop.Path.Length - 1) continue;
            var span = FacingGap(a.Edge, b.Edge);
            if (span == null || span.Value.Length * mm + eps >= search) continue;
            var s = span.Value;
            var direction = s.To - s.From;
            bool solid = (Tangent(a.Edge, s.From).Cross(direction) > 0) == loop.MaterialLeft;
            if (s.Length * mm + eps >= (solid ? p.Web : Max(p.Slot, p.Kerf))) continue;
            if (Blocked(i, j, s)) continue;
            if (solid) Distance("DFM-003", "Узкая перемычка", s, [a.Id, b.Id], p.Web);
            else
            {
                Distance("DFM-002", "Узкий паз", s, [a.Id, b.Id], p.Slot);
                Distance("DFM-008", "Паз уже ширины реза", s, [a.Id, b.Id], p.Kerf);
            }
        }
        foreach (var (i, j, span) in closest.Values)
        {
            var a = sides[i];
            var b = sides[j];
            if (loops[a.Loop].Depth == loops[b.Loop].Depth)
            {
                if (!Blocked(i, j, span))
                    Distance("DFM-003", "Узкая перемычка между вырезами", span, [a.Id, b.Id], p.Web);
            }
            else
                Distance("DFM-004", "Малый отступ до края", span, [a.Id, b.Id], p.EdgeClearance);
        }
    }

    // Only opposing faces with a common normal, not arbitrary short corner diagonals.
    static SpanMeasurement? FacingGap(Edge a, Edge b)
    {
        SpanMeasurement s;
        if (a.Line && b.Line)
        {
            var axis = Tangent(a, a.A);
            var other = Tangent(b, b.A);
            if (axis.Dot(other) >= 0 || Abs(axis.Cross(other)) > Edge.Eps) return null;
            double lo = Max(0, (b.B - a.A).Dot(axis)), hi = Min(a.Length, (b.A - a.A).Dot(axis));
            if (hi - lo <= Edge.Eps) return null;
            var from = a.A + axis * ((lo + hi) * .5);
            s = new(from, b.A + other * (from - b.A).Dot(other));
        }
        else s = Measurements.Gap(a, b);
        if (s.Length <= Edge.Eps) return null;
        var normal = (s.To - s.From) * (1 / s.Length);
        var ta = Tangent(a, s.From);
        var tb = Tangent(b, s.To);
        if (ta.Dot(tb) >= 0 || Abs(ta.Dot(normal)) > 1e-7 || Abs(tb.Dot(normal)) > 1e-7) return null;
        return s;
    }
}
