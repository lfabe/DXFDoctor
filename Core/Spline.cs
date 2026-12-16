using static System.Math;

namespace Doctor;

// Edges are only the preview/inspection chords. Their lengths and areas are
// not the measures of the original curve. TwiceArea is the signed area
// integral between a spline fragment and its chord (like an arc segment).
internal readonly record struct SplineFragment(double TwiceArea, double Deviation, double StartAngle, double EndAngle);
internal sealed record SplineMeasure(double Length, Box Bounds, SplineFragment[] Fragments);

public static partial class Dxf
{
    sealed class SplineProblem(string code, string message, P? at = null) : Exception(message)
    {
        public string Code => code;
        public P? At => at;
    }

    // DXF SPLINE: https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-DXF/files/GUID-E1F884F8-AA90-4864-A215-3182D47A9C74.htm
    sealed class SplineReader(double? unitMm, CancellationToken ct)
    {
        // With no INSUNITS, allow for the largest supported manual unit (m).
        readonly double tolerance = .001 / (unitMm ?? 1000);
        long budget = 100_000_000; // across the whole file, including rejected curves
        void Charge(int cost)
        {
            ct.ThrowIfCancellationRequested();
            if ((budget -= cost) < 0)
                throw new InvalidDataException("Превышен лимит расчёта SPLINE. Разделите чертёж.");
        }

        // Projective interpolation, storing Euclidean positions so endpoints
        // survive even when individual DXF weights are not equal to one.
        readonly record struct Pole(P Point, double W)
        {
            public static Pole Blend(Pole a, Pole b, double t)
            {
                if (t == 0) return a;
                if (t == 1) return b;
                double w = (1 - t) * a.W + t * b.W;
                return new(a.Point + (b.Point - a.Point) * (t * b.W / w), w);
            }
        }

        public SplineMeasure Read(Tag[] tags, List<Edge> edges)
        {
            int Integer(int code, double? fallback = null)
            {
                double value = Num(tags, code, fallback);
                return value == Truncate(value) && value >= 0 ? (int)value : throw new FormatException();
            }
            int flags = Integer(70), degree = Integer(71), nk = Integer(72), n = Integer(73), nf = Integer(74, 0);
            if (flags > 31 || degree is < 1 or > 25 ||
                Num(tags, 42, 0) < 0 || Num(tags, 43, 0) < 0 || Num(tags, 44, 0) < 0)
                throw new FormatException();

            // Reject duplicate components even if each copy is standard.
            _ = Num(tags, 210, 0);
            _ = Num(tags, 220, 0);
            _ = Num(tags, 230, 1);

            // Coordinates are repeated WCS tuples, not four independent
            // arrays: a missing y must not be supplied by the next point.
            P[] Points(int code, int? count)
            {
                List<P> points = [];
                double? x = null;
                bool allowZ = false;
                foreach (var tag in tags)
                {
                    if (tag.Code == code)
                    {
                        if (x != null) throw new FormatException();
                        x = Number(tag.Value);
                        allowZ = false;
                    }
                    else if (tag.Code == code + 10)
                    {
                        points.Add(new(x ?? throw new FormatException(), Number(tag.Value)));
                        x = null;
                        allowZ = true;
                    }
                    else if (tag.Code == code + 20)
                    {
                        if (!allowZ) throw new FormatException();
                        if (Number(tag.Value) != 0)
                            throw new SplineProblem("GEO-011", "Ненулевая Z в данных SPLINE");
                        allowZ = false;
                    }
                }
                if (x != null || (count == null ? points.Count > 1 : points.Count != count))
                    throw new FormatException();
                return points.ToArray();
            }

            var controls = Points(10, n);
            var fits = Points(11, nf);
            Points(12, null);
            Points(13, null);
            var knots = tags.Where(t => t.Code == 40).Select(t => Number(t.Value)).ToArray();
            var weights = tags.Where(t => t.Code == 41).Select(t => Number(t.Value)).ToArray();
            if (knots.Length != nk || weights.Length != 0 && weights.Length != n)
                throw new FormatException();
            if (n == 0 && nk == 0 && nf > 0)
                throw new SplineProblem("STR-002",
                    "SPLINE задан только точками интерполяции. Экспортируйте из САПР контрольные точки и узлы или полилинию.", fits[0]);
            if (n <= degree || nk != n + degree + 1 || knots[degree] >= knots[n])
                throw new FormatException();

            // Multiplicity p+1 at an internal knot would allow a discontinuity.
            for (int i = 1, run = 1; i < nk; i++)
            {
                if (knots[i] < knots[i - 1]) throw new FormatException();
                run = knots[i] == knots[i - 1] ? run + 1 : 1;
                if (run > degree + 1 || run > degree && knots[i] > knots[degree] && knots[i] < knots[n])
                    throw new FormatException();
            }
            double maxWeight = weights.Length == 0 ? 1 : weights.Max();
            if (maxWeight <= 0 || weights.Any(w => w / maxWeight < 1e-12 || (flags & 4) == 0 && w != 1))
                throw new FormatException();
            var poles = new Pole[n];
            for (int i = 0; i < n; i++)
                poles[i] = new(controls[i], weights.Length == 0 ? 1 : weights[i] / maxWeight);

            var fragments = new List<SplineFragment>();
            double length = 0;
            Box? hull = null;
            Span<Pole> bezier = stackalloc Pole[degree + 1];
            Span<Pole> work = stackalloc Pole[degree + 1];
            // de Boor blossom at p-j copies of the left end and j of the
            // right gives the j-th Bezier pole of this nonempty knot span.
            // This works for unclamped and periodic data without wrapping,
            // padding the DXF control net, or connecting the ends by a line.
            for (int span = degree; span < n; span++)
            {
                if (knots[span] == knots[span + 1]) continue;
                Charge((degree + 1) * degree * degree);
                for (int j = 0; j <= degree; j++)
                {
                    poles.AsSpan(span - degree, degree + 1).CopyTo(work);
                    for (int r = 1; r <= degree; r++)
                    {
                        double u = knots[r <= degree - j ? span : span + 1];
                        for (int k = degree; k >= r; k--)
                        {
                            int i = span - degree + k;
                            double alpha = (u - knots[i]) / (knots[i + degree - r + 1] - knots[i]);
                            work[k] = Pole.Blend(work[k - 1], work[k], alpha);
                        }
                    }
                    bezier[j] = work[degree];
                }
                if (edges.Count > 0 && (edges[^1].B - bezier[0].Point).Len() > Edge.Eps)
                    throw new SplineProblem("GEO-012", "Не подтверждена непрерывность SPLINE", bezier[0].Point);
                // Subdivide in a local frame. Repeated interpolation in large
                // world coordinates would corrupt the smallest control nets.
                var origin = bezier[0].Point;
                for (int j = 0; j <= degree; j++)
                    bezier[j] = new(bezier[j].Point - origin, bezier[j].W);
                length += Subdivide(bezier, origin, edges, fragments, ref hull, 0);
            }
            if ((flags & 3) != 0 && (edges[^1].B - edges[0].A).Len() > Edge.Eps)
                throw new SplineProblem("GEO-012", "Концы замкнутого SPLINE не совпадают", edges[0].A);
            return new(length, hull ?? throw new FormatException(), fragments.ToArray());
        }

        double Subdivide(ReadOnlySpan<Pole> points, P origin, List<Edge> edges, List<SplineFragment> fragments, ref Box? hull, int depth)
        {
            int p = points.Length - 1;
            Charge(p * p);
            var chord = new Edge(points[0].Point, points[p].Point);
            var d = chord.B - chord.A;
            double length = d.Len(), deviation = 0;
            double minW = points[0].W, maxW = minW;
            bool ordered = length > Edge.Eps;
            for (int i = 1; i <= p; i++)
            {
                minW = Min(minW, points[i].W);
                maxW = Max(maxW, points[i].W);
                ordered &= (points[i].Point - points[i - 1].Point).Dot(d) >= 0;
                if (i < p) deviation = Max(deviation, chord.Distance(points[i].Point));
            }
            // Positive rational weights put the entire curve in the convex
            // hull. Testing every pole catches loops and S-bends that a
            // midpoint test would miss. Monotone projections exclude returns.
            if (ordered && deviation <= tolerance && (deviation == 0 || maxW <= 2 * minW))
            {
                double twiceArea = 0, curveLength = length;
                bool converged = true;
                if (deviation > 0)
                {
                    Charge(12 * p * p);
                    var coarse = Integrate(points, Gauss4);
                    (curveLength, twiceArea) = Integrate(points, Gauss8);
                    converged = Abs(curveLength - coarse.Length) <= 2e-11 * length &&
                        Abs(twiceArea - coarse.TwiceArea) <= 2e-11 * length * length;
                }
                if (converged)
                {
                    if (edges.Count >= 300000) throw new InvalidDataException("Превышен лимит сегментов SPLINE.");
                    var world = new Edge(chord.A + origin, chord.B + origin);
                    if (world.Length <= Edge.Eps)
                        throw new SplineProblem("GEO-012", "Потеря точности координат SPLINE", world.A);
                    edges.Add(world);
                    // Enclose the curve, not just its chords: otherwise a
                    // shallow bulge can push utilization above 100 percent.
                    var box = world.Bounds();
                    for (int i = 1; i < p; i++) box = box.Add(points[i].Point + origin);
                    hull = hull?.Union(box) ?? box;

                    // Outgoing angular envelopes at the two ends. An adjacent
                    // line may cross the curve again inside the first chord.
                    double start = 0, end = 0;
                    for (int i = 1; deviation > 0 && i < p; i++)
                    {
                        var a = points[i].Point - chord.A;
                        var b = chord.B - points[i].Point;
                        if (a != default) start = Max(start, Atan2(Abs(d.Cross(a)), d.Dot(a)));
                        if (b != default) end = Max(end, Atan2(Abs(d.Cross(b)), d.Dot(b)));
                    }
                    fragments.Add(new(twiceArea, deviation, start, end));
                    return curveLength;
                }
            }
            if (depth >= 32 || length <= Edge.Eps && deviation <= Edge.Eps)
                throw new SplineProblem("GEO-012", "Вырожденный SPLINE или не достигнута точность расчёта", chord.A + origin);

            Span<Pole> left = stackalloc Pole[p + 1];
            Span<Pole> right = stackalloc Pole[p + 1];
            points.CopyTo(right);
            left[0] = right[0];
            for (int r = 1; r <= p; r++)
            {
                for (int i = 0; i <= p - r; i++) right[i] = Pole.Blend(right[i], right[i + 1], .5);
                left[r] = right[0];
            }
            return Subdivide(left, origin, edges, fragments, ref hull, depth + 1) +
                Subdivide(right, origin, edges, fragments, ref hull, depth + 1);
        }

        // Symmetric Gauss-Legendre pairs on [-1,1]. Integrate |C'| and
        // (C-C0) x C' independently of the inspection chord length.
        static readonly (double X, double Weight)[] Gauss4 =
            [(.3399810435848563, .6521451548625461), (.8611363115940526, .34785484513745385)];
        static readonly (double X, double Weight)[] Gauss8 =
            [(.1834346424956498, .362683783378362), (.525532409916329, .3137066458778873),
             (.7966664774136267, .2223810344533745), (.9602898564975363, .1012285362903763)];

        static (double Length, double TwiceArea) Integrate(ReadOnlySpan<Pole> points, (double X, double Weight)[] rule)
        {
            int p = points.Length - 1;
            Span<Pole> work = stackalloc Pole[p + 1];
            double length = 0, area = 0;
            foreach (var (x, weight) in rule)
            for (int sign = -1; sign <= 1; sign += 2)
            {
                double t = (1 + sign * x) / 2;
                for (int i = 0; i <= p; i++) work[i] = new(points[i].Point - points[0].Point, points[i].W);
                for (int k = p; k > 1; k--)
                    for (int i = 0; i < k; i++)
                        work[i] = Pole.Blend(work[i], work[i + 1], t);
                var a = work[0];
                var b = work[1];
                var q = Pole.Blend(a, b, t);
                var derivative = (b.Point - a.Point) * (p * a.W * b.W / (q.W * q.W));
                length += weight * derivative.Len();
                area += weight * q.Point.Cross(derivative);
            }
            return (length / 2, area / 2);
        }
    }
}
