using static System.Math;
using System.Numerics;

namespace Doctor;

public sealed record OptimizationOptions(double ToleranceMm = 0, bool Polylines = true, bool Curves = false)
{
    public void Validate()
    {
        if (!double.IsFinite(ToleranceMm) || ToleranceMm is < 0 or > 1000 || Curves && ToleranceMm == 0)
            throw new ArgumentException("Укажите допуск от 0 до 1000 мм. Для восстановления дуг нужен положительный допуск.");
    }
}

internal sealed class Optimizer
{
    readonly Document doc;
    readonly Revision before;
    readonly OptimizationOptions options;
    readonly double mm;
    readonly Dictionary<int, Entity> objects;
    readonly List<Change> changes = [];
    readonly CancellationToken ct;
    long budget = 10_000_000;

    Optimizer(Review review, OptimizationOptions options, CancellationToken ct)
    {
        doc = review.Document;
        before = review.Current;
        this.options = options;
        this.ct = ct;
        mm = review.Profile.Scale(doc)!.Value;
        objects = before.State.Entities.ToDictionary(o => o.Id);
    }

    public static Preview? Prepare(Review review, OptimizationOptions options, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        options.Validate();
        var check = review.Current.Check;
        if (check.Incomplete || check.Blocking || check.Metrics.Nesting == null)
            throw new InvalidOperationException("Сначала проверьте единицы, роли слоёв и замкнутость контуров резки.");
        if (options.ToleranceMm > 0 && review.Current.State.Changes.Any(c => c.Kind == ActionKind.Optimize && c.DeviationMm > 0))
            throw new InvalidOperationException("Чтобы не накапливать отклонение, отмените предыдущую оптимизацию с допуском.");
        var optimizer = new Optimizer(review, options, ct);
        foreach (var contour in check.Metrics.Nesting)
        {
            ct.ThrowIfCancellationRequested();
            optimizer.Lines(contour);
            if (!options.Polylines) continue;
            foreach (int id in contour.Objects)
                if (optimizer.objects.TryGetValue(id, out var o) && o.Editable &&
                    o.Type is "LWPOLYLINE" or "POLYLINE")
                    optimizer.Polyline(o);
        }
        return optimizer.Verify(review.Profile);
    }

    void Tick()
    {
        ct.ThrowIfCancellationRequested();
        if (--budget < 0 || changes.Count > 50000)
            throw new InvalidOperationException("Слишком сложная оптимизация. Разделите файл или уменьшите допуск.");
    }

    // A shared point must coincide exactly. Never use the graph's endpoint
    // tolerance to silently close a gap. Keep corners above 30 degrees.
    bool Continue(Edge a, Edge b)
    {
        if (!a.Line || !b.Line || a.B != b.A) return false;
        var u = a.B - a.A;
        var v = b.B - b.A;
        return u.Dot(v) > 0 && (options.ToleranceMm == 0 ? u.Cross(v) == 0 :
            Abs(u.Cross(v)) <= .5 * a.Length * b.Length);
    }

    void Lines(Contour loop)
    {
        int n = loop.Path.Length;
        if (n < 2) return;
        var edges = loop.Path;
        var ids = loop.PathIds;
        bool Eligible(int i) => objects[ids[i]] is { Type: "LINE", Editable: true };
        bool Joins(int i, int j) => Eligible(i) && Eligible(j) && Continue(edges[i], edges[j]) &&
            objects[ids[i]].Attributes == objects[ids[j]].Attributes && objects[ids[i]].Layer == objects[ids[j]].Layer;
        int start = 0;
        while (start < n && Joins((start + n - 1) % n, start)) start++;
        if (start == n)
        {
            start = 0;
            // Prefer the long tangent of a rounded rectangle over a seam
            // halfway through one of its sampled fillets.
            if (options.Curves)
                for (int i = 1; i < n; i++)
                    if (edges[i].Length > edges[start].Length * 1.01) start = i;
        }
        for (int offset = 0; offset < n;)
        {
            Tick();
            int first = (start + offset) % n;
            int count = 1;
            while (offset + count < n && Joins((first + count - 1) % n, (first + count) % n)) count++;
            offset += count;
            if (count < 2) continue;
            int[] run = Enumerable.Range(0, count).Select(i => (first + i) % n).ToArray();
            P[] points = run.Select(i => edges[i].A).Append(edges[run[^1]].B).ToArray();
            int[] owners = run.Select(i => ids[i]).ToArray();
            if (options.Curves && TryCurve(points, owners)) continue;
            void Merge(int a, int b, double error)
            {
                int[] group = owners[a..b];
                var keep = objects[group[0]];
                Edge line = keep.Edges[0].A == points[a] ? new(points[a], points[b]) : new(points[b], points[a]);
                objects[keep.Id] = keep with { Edges = [line] };
                foreach (int id in group.Skip(1)) objects.Remove(id);
                Record("OPT-001", group, line, error, group.Length - 1, $"Отрезки · {group.Length} → 1");
            }
            int cursor = 0;
            if (options.Curves)
            {
                foreach (var (lo, hi) in ArcRuns(points))
                {
                    if (lo < cursor || !TryCurve(points[lo..(hi + 1)], owners[lo..hi])) continue;
                    Simplify(points, Merge, cursor, lo);
                    cursor = hi;
                }
            }
            Simplify(points, Merge, cursor, count);
        }
    }

    // Consecutive triples with similar signed curvature suggest a fillet
    // between tangents. This only proposes a range. TryCurve still checks
    // every chord against the user tolerance.
    IEnumerable<(int, int)> ArcRuns(P[] points)
    {
        double Curvature(int i)
        {
            var a = points[i] - points[i - 1];
            var b = points[i + 1] - points[i];
            return 2 * a.Cross(b) / (a.Len() * b.Len() * (a + b).Len());
        }
        for (int i = 1; i < points.Length - 1;)
        {
            Tick();
            int lo = i - 1;
            double k = Curvature(i++);
            while (i < points.Length - 1 && Abs(Curvature(i) - k) <= Abs(k) * .002) i++;
            if (k != 0 && i - lo >= 6) yield return (lo, i);
        }
    }

    void Polyline(Entity entity)
    {
        var edges = entity.Edges;
        var removed = new HashSet<int>();
        double maxError = 0;
        // Preserve the start vertex and every bulge. In particular never
        // transfer a bulge to a different chord.
        for (int i = 0; i < edges.Length;)
        {
            Tick();
            int a = i++;
            while (i < edges.Length && Continue(edges[i - 1], edges[i])) i++;
            if (i - a < 2) continue;
            var points = edges[a..i].Select(e => e.A).Append(edges[i - 1].B).ToArray();
            Simplify(points, (lo, hi, error) =>
            {
                for (int k = lo + 1; k < hi; k++) removed.Add(a + k);
                maxError = Max(maxError, error);
            });
        }
        if (removed.Count == 0 || edges.Length - removed.Count < 2) return;
        var path = new List<Edge>();
        for (int i = 0; i < edges.Length; i++)
        {
            var e = edges[i];
            while (removed.Contains(i + 1)) e = e with { B = edges[++i].B };
            path.Add(e);
        }
        // Vertex records always refer to the original DXF. An earlier
        // exact pass may already have elided some of its vertices.
        var original = doc.Original[entity.Id - 1];
        var retained = path.Select(e => e.A).ToHashSet();
        var omitted = Enumerable.Range(0, original.Edges.Length).Where(i => !retained.Contains(original.Edges[i].A)).ToHashSet();
        if (omitted.Count != original.Edges.Length - path.Count) return;
        string? replacement = OptimizedRecords.Polyline(doc, original, omitted);
        if (replacement == null) return;
        objects[entity.Id] = entity with { Edges = path.ToArray(), Replacement = replacement };
        Record("OPT-002", [entity.Id], path[0], maxError, removed.Count,
            $"Полилиния #{entity.Id} · {edges.Length} → {path.Count}");
    }

    // Douglas-Peucker with monotone projections. The maximum distance to a
    // chord occurs at a vertex. Ordered projections cover the entire chord,
    // which bounds the reverse distance as well.
    void Simplify(P[] points, Action<int, int, double> replace, int start = 0, int? end = null)
    {
        var stack = new Stack<(int, int)>();
        stack.Push((start, end ?? points.Length - 1));
        while (stack.TryPop(out var part))
        {
            var (a, b) = part;
            if (b - a < 2) continue;
            var chord = new Edge(points[a], points[b]);
            var axis = chord.B - chord.A;
            double length = axis.Len(), last = 0, max = 0;
            int split = (a + b) / 2;
            bool ordered = length > Edge.Eps;
            for (int k = a + 1; ordered && k < b; k++)
            {
                Tick();
                var delta = points[k] - chord.A;
                double projected = axis.Dot(delta);
                if (projected <= last || projected >= axis.Dot(axis)) { ordered = false; break; }
                last = projected;
                double distance = Abs(axis.Cross(delta)) / length * mm;
                if (distance == 0 && !ExactlyCollinear(chord, points[k]))
                {
                    ordered = false;
                    break;
                }
                if (distance > max) { split = k; max = distance; }
            }
            if (ordered && max <= options.ToleranceMm)
                replace(a, b, max);
            else
            {
                stack.Push((split, b));
                stack.Push((a, split));
            }
        }
    }

    // A rounded determinant can be zero even for distinct slopes. Only
    // the ambiguous, non-axis-aligned case needs exact binary arithmetic.
    static bool ExactlyCollinear(Edge line, P p)
    {
        if (line.A.X == line.B.X) return p.X == line.A.X;
        if (line.A.Y == line.B.Y) return p.Y == line.A.Y;
        static BigInteger Units(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(Abs(x));
            int exponent = (int)(bits >> 52);
            long mantissa = bits & ((1L << 52) - 1);
            if (exponent != 0) mantissa |= 1L << 52;
            return new BigInteger(Sign(x) * mantissa) << Max(0, exponent - 1);
        }
        var ax = Units(line.A.X);
        var ay = Units(line.A.Y);
        return (Units(line.B.X) - ax) * (Units(p.Y) - ay) == (Units(line.B.Y) - ay) * (Units(p.X) - ax);
    }

    bool TryCurve(P[] points, int[] ids)
    {
        int n = ids.Length;
        bool closed = points[0] == points[n];
        if (n < (closed ? 12 : 6)) return false;
        var p = points[0];
        var u = points[closed ? n / 3 : n / 2] - p;
        var v = points[closed ? 2 * n / 3 : n] - p;
        double det = 2 * u.Cross(v);
        if (det == 0) return false;
        var center = p + (u.Left() * v.Dot(v) - v.Left() * u.Dot(u)) * (1 / det);
        double radius = (p - center).Len();
        if (!double.IsFinite(radius) || radius <= Edge.Eps || radius > 1e9 || Abs(center.X) > 1e9 || Abs(center.Y) > 1e9)
            return false;
        // On a chord with monotonically changing polar angle the radial
        // deviation is bounded by its endpoints and the foot from the centre.
        double sweep = 0, error = 0;
        for (int i = 0; i < n; i++)
        {
            Tick();
            var a = points[i] - center;
            var b = points[i + 1] - center;
            double turn = Atan2(a.Cross(b), a.Dot(b));
            if (turn * Sign(det) <= 0 || Abs(turn) > PI / 6 + 1e-10) return false;
            sweep += turn;
            var line = new Edge(points[i], points[i + 1]);
            error = Max(error, Max(Max(a.Len(), b.Len()) - radius, radius - line.Distance(center)));
        }
        if (closed ? Abs(Abs(sweep) - Tau) > 1e-8 : Abs(sweep) < PI / 6 || Abs(sweep) >= Tau) return false;
        // Leave a rounding allowance for the DXF angles written in degrees.
        error = (error + Edge.Eps) * mm;
        if (error > options.ToleranceMm) return false;
        var start = closed ? center + new P(radius, 0) : sweep > 0 ? p : points[n];
        var end = closed ? start : sweep > 0 ? points[n] : p;
        var curve = new Edge(start, end, center, radius, closed ? Tau : Abs(sweep));
        var keep = objects[ids[0]];
        var replacement = OptimizedRecords.Curve(doc, keep, curve);
        if (replacement == null) return false;
        objects[keep.Id] = keep with { Type = closed ? "CIRCLE" : "ARC", Edges = [curve], Replacement = replacement };
        foreach (int id in ids.Skip(1)) objects.Remove(id);
        Record(closed ? "OPT-004" : "OPT-003", ids, curve, error, n - 1,
            $"{(closed ? "Окружность" : "Дуга")} R{radius * mm:0.####} мм · {n} → 1");
        return true;
    }

    void Record(string code, int[] ids, Edge result, double error, int saved, string text)
    {
        changes.Add(new(ActionKind.Optimize, code, ids, null, result.A, result.Circle ? result.Point(.5) : result.B,
            error, $"{text}  ·  Δ {error:G8} мм")
            { ToleranceMm = options.ToleranceMm, SavedSegments = saved });
    }

    Preview? Verify(Profile profile)
    {
        if (changes.Count == 0) return null;
        Tick();
        var entities = before.State.Entities.Where(e => objects.ContainsKey(e.Id)).Select(e => objects[e.Id]).ToArray();
        var state = new State(entities, [.. before.State.Changes, .. changes]);
        // Use the actual serialized primitives for the preview, including
        // rounding of angles. Keep the source IDs and offsets for export.
        var parsed = Dxf.Parse(Dxf.Write(doc, state), ct: ct);
        if (parsed.Problems.Length > 0 || parsed.Original.Length != entities.Length)
            throw new InvalidOperationException("Не удалось проверить структуру оптимизированного DXF.");
        for (int i = 0; i < entities.Length; i++)
        {
            var e = entities[i];
            var copy = parsed.Original[i];
            if (copy.Layer != e.Layer || copy.Type != e.Type || copy.Handle != e.Handle ||
                (e.Replacement == null && e.Attributes != copy.Attributes) ||
                !(e.Edges.SequenceEqual(copy.Edges) || e.Replacement != null && e.Type is "ARC" or "CIRCLE" &&
                  copy.Edges.Single().Same(e.Edges.Single(), Edge.Eps)))
                throw new InvalidOperationException($"Не удалось подтвердить геометрию объекта #{e.Id}.");
            if (e.Replacement != null) entities[i] = e with { Edges = copy.Edges, Attributes = copy.Attributes };
        }
        var after = Inspector.Run(doc, state, profile, ct);
        var old = before.Check.Metrics;
        var next = after.Metrics;
        if (after.Incomplete || after.Blocking || next.Nesting == null || old.FreeEnds != next.FreeEnds ||
            old.Components != next.Components || old.Intersections != next.Intersections ||
            next.Segments != old.Segments - changes.Sum(c => c.SavedSegments) ||
            !Topology(old.Nesting!).SequenceEqual(Topology(next.Nesting)))
            throw new InvalidOperationException("Изменилась топология или появились ошибки. Уменьшите допуск.");
        return new(before, new(state, after), changes.ToArray());
    }

    IEnumerable<(int Id, int Depth, int Parent)> Topology(Contour[] loops)
    {
        int[] keys = loops.Select(loop => loop.Objects.Where(objects.ContainsKey).Min()).ToArray();
        return loops.Select((loop, i) => (keys[i], loop.Depth, loop.Parent < 0 ? -1 : keys[loop.Parent])).Order();
    }
}
