namespace Doctor;

// Work in physical millimetres. No rounding, rotation or coalescing is written to the DXF.
public static class PartMatcher
{
    public const double Tolerance = 0.00001;
    readonly record struct Feature(Role Role, Edge Edge)
    {
        public P Center => Edge.Circle ? Edge.C : (Edge.A + Edge.B) * .5;
        public IEnumerable<P> Anchors()
        {
            if (Edge.Circle) yield return Edge.C;
            else
            {
                yield return Edge.A;
                yield return Edge.B;
                if (!Edge.Line) yield return Edge.Point(.5);
            }
        }
    }

    // Join adjacent pieces of the same line or circular arc on a validated closed path.
    static IEnumerable<Edge> Normalize(Edge[] path, double mm)
    {
        static Edge? Join(Edge a, Edge b)
        {
            if (a.Line != b.Line || a.Circle || b.Circle || (a.B - b.A).Len() > Edge.Eps) return null;
            if (a.Line)
            {
                var straight = new Edge(a.A, b.B);
                return (a.B - a.A).Dot(b.B - b.A) > 0 && straight.Distance(a.B) <= Edge.Eps ? straight : null;
            }
            if ((a.C - b.C).Len() > Edge.Eps || Math.Abs(a.Radius - b.Radius) > Edge.Eps ||
                Math.Sign(a.Sweep) != Math.Sign(b.Sweep)) return null;
            double sweep = a.Sweep + b.Sweep;
            if ((a.A - b.B).Len() <= Edge.Eps && Math.Abs(sweep) > Math.PI)
                sweep = Math.CopySign(Math.Tau, sweep);
            return a with { B = b.B, Sweep = sweep };
        }
        var pieces = new List<Edge>();
        foreach (var e in path)
        {
            var scaled = e with { A = e.A * mm, B = e.B * mm, C = e.C * mm, Radius = e.Radius * mm };
            if (pieces.Count != 0 && Join(pieces[^1], scaled) is { } joined) pieces[^1] = joined;
            else pieces.Add(scaled);
        }
        if (pieces.Count > 1 && Join(pieces[^1], pieces[0]) is { } wrap)
        {
            pieces[0] = wrap;
            pieces.RemoveAt(pieces.Count - 1);
        }
        return pieces;
    }

    sealed class Shape
    {
        readonly Feature[] features;
        readonly P center, anchor;
        readonly Dictionary<(long X, long Y), List<int>> index = new();
        public (int Count, int Lines, int Circles, int Engraving) Key { get; }
        static (long, long) Cell(P p) => ((long)Math.Floor(p.X / Tolerance), (long)Math.Floor(p.Y / Tolerance));

        public Shape(Review review, CancellationToken ct)
        {
            var mm = review.Profile.Scale(review.Document)!.Value;
            var cuts = review.Current.Check.Metrics.Nesting!.SelectMany(c => Normalize(c.Path, mm))
                .Select(e => new Feature(Role.Cut, e));
            var engraving = review.Current.State.Entities.Where(o => review.Profile.Of(o.Layer) == Role.Engrave)
                .SelectMany(o => o.Edges).Select(e => new Feature(Role.Engrave,
                    e with { A = e.A * mm, B = e.B * mm, C = e.C * mm, Radius = e.Radius * mm }));
            features = cuts.Concat(engraving).ToArray();
            Key = (features.Length, features.Count(f => f.Edge.Line), features.Count(f => f.Edge.Circle),
                features.Count(f => f.Role == Role.Engrave));
            var origin = features[0].Center;
            var sum = new P();
            for (int i = 0; i < features.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var p = features[i].Center;
                sum += p - origin;
                var key = Cell(p);
                if (!index.TryGetValue(key, out var list)) index[key] = list = [];
                list.Add(i);
            }
            center = origin + sum * (1.0 / features.Length);
            // A rigid motion maps this centroid to the other centroid. A farthest
            // point gives a well-conditioned direction even on a nearly round part.
            anchor = features.SelectMany(f => f.Anchors()).Select(p => p - center).MaxBy(p => p.Len());
        }

        public bool Fits(Shape other, bool reflect, CancellationToken ct)
        {
            var source = reflect ? new P(anchor.X, -anchor.Y) : anchor;
            double radius = source.Len();
            if (Math.Abs(radius - other.anchor.Len()) > 2 * Tolerance) return false;
            if (radius <= Edge.Eps) return Check(1, 0);
            foreach (var point in other.features.SelectMany(f => f.Anchors()))
            {
                ct.ThrowIfCancellationRequested();
                var target = point - other.center;
                double length = target.Len();
                if (length <= Edge.Eps || Math.Abs(radius - length) > 2 * Tolerance) continue;
                if (Check(source.Dot(target) / (length * radius), source.Cross(target) / (length * radius))) return true;
            }
            return false;

            bool Check(double cos, double sin)
            {
                P Transform(P p)
                {
                    var d = p - center;
                    double y = reflect ? -d.Y : d.Y;
                    return other.center + new P(d.X * cos - y * sin, d.X * sin + y * cos);
                }
                var used = new HashSet<int>();
                foreach (var feature in features)
                {
                    ct.ThrowIfCancellationRequested();
                    var e = feature.Edge;
                    var moved = new Edge(Transform(e.A), Transform(e.B), Transform(e.C), e.Radius, reflect ? -e.Sweep : e.Sweep);
                    var (x, y) = Cell(Transform(feature.Center));
                    bool found = false;
                    for (long u = x - 1; !found && u <= x + 1; u++)
                    for (long v = y - 1; !found && v <= y + 1; v++)
                    {
                        if (!other.index.TryGetValue((u, v), out var bucket)) continue;
                        foreach (int i in bucket)
                        {
                            var candidate = other.features[i];
                            if (used.Contains(i) || candidate.Role != feature.Role || !moved.Same(candidate.Edge, Tolerance)) continue;
                            used.Add(i);
                            found = true;
                            break;
                        }
                    }
                    if (!found) return false;
                }
                return true;
            }
        }
    }

    public static Dictionary<BatchItem, string> Find(IEnumerable<BatchItem> items, CancellationToken ct = default)
    {
        var matches = new Dictionary<BatchItem, string>();
        int group = 0;
        // Inspection chords do not establish equality at matching tolerance.
        var valid = items.Where(i => i.Check is { Incomplete: false, Blocking: false, Metrics.Nesting.Length: > 0 }
            && !i.Review!.Current.State.Entities.Any(o => o.Spline != null && i.Review.Profile.Of(o.Layer) != Role.Construction));
        foreach (var set in valid.Select(i =>
        {
            ct.ThrowIfCancellationRequested();
            return (Item: i, Shape: new Shape(i.Review!, ct));
        }).GroupBy(pair => pair.Shape.Key))
        {
            var remaining = set.ToList();
            while (remaining.Count > 1)
            {
                var first = remaining[0];
                remaining.RemoveAt(0);
                var same = new List<BatchItem> { first.Item };
                var mirrors = new List<BatchItem>();
                for (int j = remaining.Count - 1; j >= 0; j--)
                {
                    ct.ThrowIfCancellationRequested();
                    var next = remaining[j];
                    if (first.Shape.Fits(next.Shape, false, ct)) same.Add(next.Item);
                    else if (first.Shape.Fits(next.Shape, true, ct)) mirrors.Add(next.Item);
                    else continue;
                    remaining.RemoveAt(j);
                }
                if (same.Count + mirrors.Count < 2) continue;
                group++;
                foreach (var item in same) matches[item] = mirrors.Count == 0 ? $"№{group}" : $"№{group} А";
                foreach (var item in mirrors) matches[item] = $"№{group} Б";
            }
        }
        return matches;
    }
}
