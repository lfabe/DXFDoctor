using static System.Math;
using static Doctor.Edge;

namespace Doctor;

public static class Inspector
{
    record Segment(Edge E, Entity Owner, Box Bounds, Role Role, SplineFragment Fragment);
    record Tip(int Index, P Point);
    public static Result Run(Document doc, State state, Profile profile, CancellationToken ct = default)
    {
        profile.Validate();
        var issues = doc.Problems.ToList();
        double? scale = profile.Scale(doc);
        double mm = scale ?? 1;
        if (scale == null)
            issues.Add(new("STR-001", Level.Incomplete, "Укажите единицы чертежа в профиле"));
        else if (doc.UnitMm != null && doc.UnitMm != scale)
            issues.Add(new("STR-001", Level.Incomplete, "Единицы отличаются от заголовка DXF"));
        double near = scale == null ? 0 : profile.Near / mm;
        double gap = scale == null ? 0 : profile.Gap / mm;
        var layers = new HashSet<string>();
        var lengths = new Dictionary<string, double>();
        var missingSpline = new HashSet<string>();
        double maxDeviation = 0;
        Entity? firstSpline = null;
        var list = new List<Segment>();
        Box? bounds = null;
        Box? cutBounds = null;
        int total = 0;
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (issues.Count > 50000)
                throw new InvalidDataException("Более 50 000 замечаний. Разделите чертёж или уменьшите допуски.");
        }
        foreach (var o in state.Entities)
        {
            Check();
            var role = profile.Of(o.Layer);
            if (layers.Add(o.Layer) && role == Role.Unassigned)
                issues.Add(new("STR-003", Level.Incomplete, "Назначьте роль слоя «" + o.Layer + "»", o.Anchor, [o.Id]));
            if (o.Spline is SplineMeasure spline)
            {
                bounds = bounds?.Union(spline.Bounds) ?? spline.Bounds;
                if (role == Role.Cut) cutBounds = cutBounds?.Union(spline.Bounds) ?? spline.Bounds;
                lengths[o.Layer] = lengths.GetValueOrDefault(o.Layer) + spline.Length * mm;
                if (role != Role.Construction)
                {
                    firstSpline ??= o;
                    if (scale != null && spline.Length * mm < profile.Short)
                        issues.Add(new("GEO-004", Level.Warning, "Короткий SPLINE", o.Anchor, [o.Id], spline.Length * mm, profile.Short));
                }
            }
            else if (o.Type == "SPLINE") missingSpline.Add(o.Layer);

            for (int index = 0; index < o.Edges.Length; index++)
            {
                Check();
                var e = o.Edges[index];
                total++;
                var b = e.Bounds();
                bounds = bounds?.Union(b) ?? b;
                if (role == Role.Cut) cutBounds = cutBounds?.Union(b) ?? b;
                if (o.Spline == null) lengths[o.Layer] = lengths.GetValueOrDefault(o.Layer) + e.Length * mm;
                if (role == Role.Construction)
                    continue;
                if (e.Length <= Eps)
                {
                    issues.Add(new("GEO-003", Level.Error, "Нулевая длина", e.A, [o.Id], e.Length * scale, Eps * scale));
                    continue;
                }
                if (o.Spline == null && scale != null && e.Length * mm < profile.Short)
                    issues.Add(new("GEO-004", Level.Warning, "Короткий сегмент", e.Point(.5), [o.Id], e.Length * mm, profile.Short));
                var fragment = o.Spline?.Fragments[index] ?? default;
                maxDeviation = Max(maxDeviation, fragment.Deviation);
                list.Add(new(e, o, b, role, fragment));
            }
        }
        if (firstSpline != null)
            issues.Add(new("GEO-013", Level.Warning,
                "SPLINE: длина и площадь по кривой, контуры и привязки по хордам. Габариты с запасом. В DXF сохраняется сплайн.",
                firstSpline.Anchor, [firstSpline.Id]));
        foreach (var layer in missingSpline) lengths.Remove(layer);
        if (!list.Any(s => s.Role == Role.Cut))
            issues.Add(new("STR-005", Level.Incomplete, "Нет геометрии резки для лазерного профиля"));
        bool canEdit = issues.All(i => i.Level != Level.Incomplete);
        var seg = list.ToArray();
        var parent = Enumerable.Range(0, seg.Length).ToArray();
        int Root(int n)
        {
            while (n != parent[n])
            {
                parent[n] = parent[parent[n]];
                n = parent[n];
            }
            return n;
        }
        var nodes = new Dictionary<(string, long, long), List<Tip>>();
        var ends = new List<Tip>?[seg.Length * 2];
        void Connect(int i, P p)
        {
            var layer = seg[i / 2].Owner.Layer;
            long x = (long)Floor(p.X / Eps), y = (long)Floor(p.Y / Eps);
            List<Tip>? node = null;
            for (long a = x - 1; a <= x + 1 && node == null; a++)
                for (long b = y - 1; b <= y + 1; b++)
                    if (nodes.TryGetValue((layer, a, b), out var n) && (n[0].Point - p).Len() <= Eps)
                    {
                        node = n;
                        break;
                    }
            if (node == null)
                nodes[(layer, x, y)] = node = [];
            else
                parent[Root(i / 2)] = Root(node[0].Index / 2);
            node.Add(new(i, p));
            ends[i] = node;
        }
        for (int i = 0; i < seg.Length; i++)
        {
            Check();
            if (seg[i].E.Circle)
                continue;
            Connect(2 * i, seg[i].E.A);
            Connect(2 * i + 1, seg[i].E.B);
        }
        var free = new List<Tip>();
        var branched = new HashSet<int>();
        foreach (var node in nodes.Values)
        {
            Check();
            var s = seg[node[0].Index / 2];
            if (node.Count == 1)
                free.Add(node[0]);
            if (node.Count > 2)
                branched.Add(Root(node[0].Index / 2));
            if (node.Count > 2 && !Letter(s))
                issues.Add(new("GEO-010", Severity(s), "Ветвление · " + node.Count + " концов",
                node[0].Point, node.Select(t => seg[t.Index / 2].Owner.Id).Distinct().ToArray()));
        }
        var candidates = new List<int>[free.Count];
        for (int i = 0; i < free.Count; i++)
            candidates[i] = [];
        if (gap > Eps)
        foreach (var (i, j) in Pairs(free.Select(t => Box.Of(t.Point)).ToArray(), gap, ct))
        {
            var a = free[i];
            var b = free[j];
            var s = seg[a.Index / 2];
            var v = seg[b.Index / 2];
            if (s.Owner.Layer != v.Owner.Layer || a.Index / 2 == b.Index / 2 || (a.Point - b.Point).Len() > gap)
                continue;
            candidates[i].Add(j);
            candidates[j].Add(i);
            if (candidates[i].Count > 500 || candidates[j].Count > 500)
                throw new InvalidDataException("Слишком много соседей. Уменьшите порог разрыва.");
        }
        for (int i = 0; i < free.Count; i++)
        {
            Check();
            var a = free[i];
            var s = seg[a.Index / 2];
            if (s.Role != Role.Cut || !profile.ClosedCut)
                continue;
            if (candidates[i].Count == 0)
                issues.Add(new("GEO-008", Level.Error, "Свободный конец", a.Point, [s.Owner.Id]));
            if (candidates[i].Count > 1)
                issues.Add(new("GEO-010", Level.Error, "Несколько вариантов замыкания", a.Point, [s.Owner.Id], null, profile.Gap));
            foreach (int j in candidates[i])
            {
                if (j <= i)
                    continue;
                var b = free[j];
                var v = seg[b.Index / 2];
                double size = (a.Point - b.Point).Len() * mm;
                bool moveA = s.Owner.Editable && s.Owner.Type == "LINE";
                // Prefer extending a line along its own axis over rotating its neighbour.
                if (moveA && v.Owner.Editable && v.Owner.Type == "LINE")
                {
                    var d = b.Point - a.Point;
                    moveA = Abs((s.E.B - s.E.A).Cross(d)) / s.E.Length
                        <= Abs((v.E.B - v.E.A).Cross(d)) / v.E.Length;
                }
                var mover = moveA ? s : v;
                bool allowed = canEdit && profile.Join && candidates[i].Count == 1 && candidates[j].Count == 1
                    && Root(a.Index / 2) == Root(b.Index / 2) && !branched.Contains(Root(a.Index / 2))
                    && mover.Owner.Type == "LINE" && mover.Owner.Editable
                    && size <= profile.Budget && !state.Changes.Any(c => c.Kind == ActionKind.Close && c.Affected.Contains(mover.Owner.Id));
                issues.Add(new("GEO-005", Level.Error, "Разрыв контура", moveA ? a.Point : b.Point,
                    moveA ? [s.Owner.Id, v.Owner.Id] : [v.Owner.Id, s.Owner.Id], size, profile.Gap,
                    allowed ? ActionKind.Close : ActionKind.None, moveA ? b.Point : a.Point));
                Check();
            }
        }
        int crossings = 0;
        var returns = new List<(int IssueIndex, int Keep, int Remove, int Neighbor, P Corner)>();
        var openRoots = free.Select(t => Root(t.Index / 2)).ToHashSet();
        var modified = state.Changes.SelectMany(c => c.Affected).ToHashSet();
        var wholeCopies = new HashSet<(int, int)>();
        foreach (var (i, j) in Pairs(seg.Select(s => s.Bounds).ToArray(), Max(near, Eps + 2 * maxDeviation), ct))
        {
            Check();
            var a = seg[i];
            var b = seg[j];
            var x = a.E;
            var y = b.E;
            int[] ids = [a.Owner.Id, b.Owner.Id];
            var level = a.Role == Role.Cut && b.Role == Role.Cut ? Level.Error : Level.Warning;
            bool safe = canEdit && profile.Clean && a.Owner.Editable && b.Owner.Editable && ids[0] != ids[1] &&
                a.Owner.Type == b.Owner.Type && a.Owner.Layer == b.Owner.Layer && a.Owner.Attributes == b.Owner.Attributes;
            bool exact = x.Same(y, 0);
            if (exact || near > 0 && (ids[0] != ids[1] || a.Owner.Spline == null) && x.Same(y, near))
            {
                if (exact && safe && !wholeCopies.Add((ids[0], ids[1])))
                    continue;
                issues.Add(new("GEO-001", level, exact ? "Точный дубликат" : "Близкий дубликат", x.Point(.5), ids,
                    exact ? 0 : null, exact ? 0 : profile.Near, exact && safe ? ActionKind.Duplicate : ActionKind.None));
                if (exact)
                    continue;
            }
            if (x.OverlapSpan(y) is SpanMeasurement overlap)
            {
                bool collinear = x.CanMerge(y);
                var fix = safe && a.Owner.Type == "LINE" && collinear ? ActionKind.Merge : ActionKind.None;
                if (safe && a.Role == Role.Cut && a.Owner.Type == "LINE" && Root(i) == Root(j))
                {
                    var (k, r) = x.Length > y.Length ? (i, j) : (j, i);
                    var keep = seg[k];
                    var back = seg[r];
                    if (keep.E.TryTrimReturn(back.E, out _, out var corner))
                    {
                        // A union leaves the projecting tip in place. Never merge this pair.
                        fix = ActionKind.None;
                        var node = ends[2 * r + (back.E.A == corner ? 0 : 1)]!;
                        if (node.Count == 2 && !openRoots.Contains(Root(k)) && !branched.Contains(Root(k)) &&
                            !modified.Contains(keep.Owner.Id) && !modified.Contains(back.Owner.Id) &&
                            back.E.Length * mm <= profile.ReturnLimit && (keep.E.Length - back.E.Length) * mm >= profile.Short)
                        {
                            var neighbor = node.First(t => t.Index / 2 != r);
                            var next = seg[neighbor.Index / 2];
                            if (neighbor.Point == corner && next.E.Line && next.Owner.Id != keep.Owner.Id &&
                                next.Owner.Attributes == keep.Owner.Attributes)
                                returns.Add((issues.Count, keep.Owner.Id, back.Owner.Id, next.Owner.Id, corner));
                        }
                    }
                }
                issues.Add(new Issue("GEO-002", level,
                    collinear ? "Наложение отрезков" : "Почти совпадающие участки",
                    (overlap.From + overlap.To) * .5, ids, overlap.Length * scale, collinear ? 0 : Eps * scale,
                    fix)
                    { OverlapSpan = overlap });
                continue;
            }
            // Intentional stroke junctions within lettering (А, Ж, Т, ...).
            // Duplicate strokes, overlaps and contacts with other layers are still checked.
            if (Letter(a) && Letter(b)) continue;
            bool same = Root(i) == Root(j);
            bool contact = false;
            foreach (var (p, tangent) in Contacts(x, y))
            {
                contact = true;
                if (same && x.End(p) && y.End(p))
                    continue;
                bool touch = tangent || x.End(p) || y.End(p);
                crossings++;
                issues.Add(new(same ? "GEO-006" : touch ? "GEO-015" : "GEO-007", level,
                    same ? "Самопересечение" : touch ? "Касание контуров" : "Пересечение контуров", p, ids));
                if (x.End(p) != y.End(p) && a.Owner.Layer == b.Owner.Layer)
                    issues.Add(new("GEO-010", level, "Т-образное соединение", p, ids));
            }
            // A tangency between two approximation vertices may not hit the
            // chord itself. Reject ambiguous clearance within the combined
            // hull deviation rather than silently certifying separation.
            double uncertainty = a.Fragment.Deviation + b.Fragment.Deviation;
            if (uncertainty <= 0 || !a.Bounds.Overlaps(b.Bounds, uncertainty + Eps)) continue;
            if (x.End(y.A) || x.End(y.B))
            {
                var at = x.End(y.A) ? y.A : y.B;
                if (AmbiguousJoin(a, b, at))
                    issues.Add(new("GEO-014", level, "Возможно повторное пересечение SPLINE рядом со стыком. Проверьте в САПР.", at, ids));
            }
            else if (!contact)
            {
                var span = Measurements.Gap(x, y);
                if (span.Length <= uncertainty + Eps)
                    issues.Add(new("GEO-014", level, "Возможно касание SPLINE. Проверьте участок в САПР.",
                        span.From, ids, span.Length * scale, uncertainty * scale, Target: span.To));
            }
        }
        if (returns.Count > 0)
        {
            // Require precisely the two symptoms of this return at the corner.
            // A third contact, a duplicate or another overlap makes it ambiguous.
            var contacts = issues.Where(i => i.Ids != null && i.Code != "GEO-004")
                .SelectMany(i => i.Ids!.Select(id => (id, issue: i))).ToLookup(p => p.id, p => p.issue);
            foreach (var (index, keep, remove, neighbor, corner) in returns)
            {
                Check();
                var related = contacts[keep];
                bool AtCorner(Issue i) => i.Ids!.Contains(neighbor) && i.At is P p && (p - corner).Len() <= Eps;
                if (contacts[remove].Count() != 1 || related.Count() != 3 ||
                    !related.Any(i => i.Code == "GEO-006" && AtCorner(i)) ||
                    !related.Any(i => i.Code == "GEO-010" && AtCorner(i))) continue;
                issues[index] = issues[index] with { Text = "Возврат контура", Ids = [keep, remove], Fix = ActionKind.TrimReturn };
            }
        }
        var groups = Enumerable.Range(0, seg.Length).GroupBy(Root).ToArray();
        double? area = null;
        int? holes = null;
        Contour[]? nesting = null;
        var cuts = groups.Where(g => seg[g.First()].Role == Role.Cut).ToArray();
        if (canEdit && !issues.Any(i => i.Level == Level.Error) && cuts.Length <= 2000
            && nodes.Values.All(n => seg[n[0].Index / 2].Role != Role.Cut || n.Count == 2))
        {
            (area, holes, nesting) = Areas(cuts, seg, ends, mm, ct);
        }
        bool unitsKnown = !issues.Any(i => i.Code == "STR-001");
        double? engraving = unitsKnown && !missingSpline.Any(l => profile.Of(l) == Role.Engrave) && layers.All(l => profile.Of(l) != Role.Unassigned)
            ? lengths.Where(pair => profile.Of(pair.Key) == Role.Engrave).Sum(pair => pair.Value)
            : null;
        double? cutLength = cuts.Length == 0 || !unitsKnown || missingSpline.Any(l => profile.Of(l) == Role.Cut)
            ? null
            : lengths.Where(pair => profile.Of(pair.Key) == Role.Cut).Sum(pair => pair.Value);
        var result = new Result(issues.OrderByDescending(i => i.Fix != ActionKind.None).ThenBy(i => i.Level).ThenBy(i => i.Code, StringComparer.Ordinal).ToArray(),
            new(state.Entities.Length, total, groups.Length, free.Count, crossings, bounds, unitsKnown ? lengths : null, cutLength, area, holes, nesting, cutBounds, engraving)
            { HasCutSpline = list.Any(s => s.Role == Role.Cut && s.Owner.Spline != null) });
        return Dfm.Check(result, profile.Dfm, scale, ct);
    }

    // The positive-weight control hull lies inside a cone at a common
    // endpoint. Disjoint cones rule out a second meeting in these fragments.
    static bool AmbiguousJoin(Segment a, Segment b, P at)
    {
        static (P Axis, double Angle) Cone(Segment s, P at, Segment other)
        {
            var e = s.E;
            bool forward = (at - e.A).Len() <= Eps;
            if (e.Line)
                return forward ? (e.B - e.A, s.Fragment.StartAngle) : (e.A - e.B, s.Fragment.EndAngle);
            var tangent = ((forward ? e.A : e.B) - e.C).Left() * (Sign(e.Sweep) * (forward ? 1 : -1));
            double reach = other.E.Length + other.Fragment.Deviation + Eps;
            // A circle's secant rotates by half the swept angle. A major
            // arc can also approach the vertex from its far end.
            double half = Abs(e.Sweep) / 2;
            if (half <= PI / 2 || (e.A - e.B).Len() > reach)
                half = Min(half, Asin(Min(1, reach / (2 * e.Radius))));
            return (tangent, half);
        }
        var x = Cone(a, at, b);
        var y = Cone(b, at, a);
        return Atan2(Abs(x.Axis.Cross(y.Axis)), x.Axis.Dot(y.Axis)) <= x.Angle + y.Angle;
    }

    static bool Letter(Segment s) => s.Role == Role.Engrave && s.Owner.Layer == Marking.Layer;
    static Level Severity(Segment s) => s.Role == Role.Cut ? Level.Error : Level.Warning;

    // Use the same numerical tolerance as the endpoint graph for T-junctions.
    // Do not extend the analytical primitives used by the ruler or by repairs.
    static IEnumerable<(P Point, bool Tangent)> Contacts(Edge a, Edge b)
    {
        bool found = false;
        foreach (var hit in a.Hits(b).Distinct())
        {
            found = true;
            yield return hit;
        }
        if (found || !a.Line || !b.Line) yield break;
        static bool OnInterior(P p, Edge line) => !line.End(p) && line.Distance(p) <= Eps;
        if (OnInterior(a.A, b)) yield return (a.A, true);
        else if (OnInterior(a.B, b)) yield return (a.B, true);
        else if (OnInterior(b.A, a)) yield return (b.A, true);
        else if (OnInterior(b.B, a)) yield return (b.B, true);
    }

    // A bounding volume hierarchy limits candidate pairs without quantizing curves.
    internal static IEnumerable<(int, int)> Pairs(Box[] boxes, double tol, CancellationToken ct)
    {
        if (boxes.Length == 0)
            yield break;
        int[] index = Enumerable.Range(0, boxes.Length).ToArray();
        // A balanced split halves the largest leaf (rounding up) at every level.
        const int leafSize = 12;
        int leaves = 1;
        while ((long)leaves * leafSize < boxes.Length) leaves *= 2;
        Box[] tree = new Box[2 * leaves];
        void Build(int n, int l, int r)
        {
            ct.ThrowIfCancellationRequested();
            var b = boxes[index[l]];
            for (int i = l + 1; i < r; i++)
                b = b.Union(boxes[index[i]]);
            tree[n] = b;
            if (r - l <= leafSize)
                return;
            var byX = b.Width >= b.Height;
            Array.Sort(index, l, r - l, Comparer<int>.Create((a, c) => byX ?
                boxes[a].Center.X.CompareTo(boxes[c].Center.X) : boxes[a].Center.Y.CompareTo(boxes[c].Center.Y)));
            Build(n * 2, l, (l + r) / 2);
            Build(n * 2 + 1, (l + r) / 2, r);
        }
        Build(1, 0, index.Length);
        var stack = new Stack<(int, int, int)>();
        long budget = 30000000;
        for (int i = 0; i < boxes.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            stack.Push((1, 0, index.Length));
            while (stack.TryPop(out var item))
            {
                var (n, l, r) = item;
                if (!boxes[i].Overlaps(tree[n], tol))
                    continue;
                if (r - l > leafSize)
                {
                    stack.Push((n * 2, l, (l + r) / 2));
                    stack.Push((n * 2 + 1, (l + r) / 2, r));
                }
                else
                for (int k = l; k < r; k++)
                {
                    int j = index[k];
                    if (j > i && boxes[i].Overlaps(boxes[j], tol))
                    {
                        if (--budget < 0)
                            throw new InvalidDataException("Превышен лимит пар объектов.");
                        yield return (i, j);
                    }
                }
            }
        }
    }

    // Green's theorem plus signed circular segments. Determine nesting with a ray
    // avoiding all vertices and tangencies, or leave the metrics undefined.
    static (double?, int?, Contour[]?) Areas(IGrouping<int, int>[] groups, Segment[] seg, List<Tip>?[] ends, double mm, CancellationToken ct)
    {
        if (groups.Sum(g => (long)g.Count()) * groups.Length > 5000000)
            return default;
        var nesting = new List<Contour>();
        var containers = new List<List<int>>();
        // A contour cannot contain the reference point outside its bounds.
        // Segment bounds include the extrema of arcs, not just endpoints.
        var bounds = groups.Select(group => group.Select(j => seg[j].Bounds)
            .Aggregate((a, b) => a.Union(b))).ToArray();
        double sum = 0;
        int holes = 0;
        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            int start = group.First() * 2, i = start;
            P p = seg[start / 2].E.A;
            double twice = 0;
            var path = new List<Edge>();
            var ids = new List<int>();
            int count = 0;
            do
            {
                var e = seg[i / 2].E;
                ids.Add(seg[i / 2].Owner.Id);
                path.Add(i % 2 == 0 ? e : e with { A = e.B, B = e.A, Sweep = -e.Sweep });
                twice += (i % 2 == 0 ? 1 : -1) * ((e.A - p).Cross(e.B - p) + e.Radius * e.Radius * (e.Sweep - Sin(e.Sweep))
                    + seg[i / 2].Fragment.TwiceArea);
                if (e.Circle)
                    break;
                var node = ends[i ^ 1]!;
                i = node[0].Index == (i ^ 1) ? node[1].Index : node[0].Index;
                if (++count > seg.Length)
                    return default;
            } while (i != start);
            var enclosing = new List<int>();
            containers.Add(enclosing);
            var ray = new Edge(p, p + new P(1e11, 1.324717957e10));
            for (int g = 0; g < groups.Length; g++)
            {
                var other = groups[g];
                if (other == group || !bounds[g].Overlaps(Box.Of(p), Eps))
                    continue;
                bool inside = false;
                foreach (var j in other)
                {
                    var e = seg[j].E;
                    foreach (var (q, t) in ray.Hits(e))
                    {
                        if (t || e.End(q))
                            return default;
                        inside = !inside;
                    }
                }
                if (inside)
                    enclosing.Add(g);
            }
            int depth = enclosing.Count;
            bool hole = depth % 2 == 1;
            if (hole)
                holes++;
            sum += (hole ? -1 : 1) * Abs(twice) / 2;
            nesting.Add(new(group.Select(j => seg[j].Owner.Id).Distinct().ToArray(), depth, Abs(twice) * mm * mm / 2)
                { Path = path.ToArray(), PathIds = ids.ToArray(), MaterialLeft = (twice > 0) != hole });
        }
        for (int i = 0; i < nesting.Count; i++)
            if (containers[i].Count > 0)
                nesting[i] = nesting[i] with { Parent = containers[i].MaxBy(j => nesting[j].Depth) };
        return (sum * mm * mm, holes, nesting.ToArray());
    }
}
