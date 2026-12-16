namespace Doctor;

public enum SnapKind
{
    Endpoint, Center, Intersection, Midpoint, Quadrant, Perpendicular, Nearest
}

public readonly record struct SnapPoint(P Point, SnapKind Kind);

/// <summary>Snaps in drawing units. The view supplies the search radius at its current zoom.</summary>
public sealed class MeasureSnap
{
    readonly record struct Item(Edge Edge, string Layer, Box Bounds, int SplineId, bool Start, bool End);
    readonly Item[] items;
    readonly Box[] blocks;
    const int BlockSize = 64;
    static readonly P[] Axes = [new(1, 0), new(0, 1), new(-1, 0), new(0, -1)];

    public MeasureSnap(IEnumerable<Entity> objects)
    {
        var entries = new List<Item>();
        foreach (var entity in objects)
        for (int i = 0; i < entity.Edges.Length; i++)
        {
            var edge = entity.Edges[i];
            // An arc's centre can lie well outside its swept bounds.
            var box = edge.Bounds();
            entries.Add(new(edge, entity.Layer, edge.Line ? box : box.Add(edge.C),
                entity.Spline == null ? 0 : entity.Id, i == 0, i == entity.Edges.Length - 1));
        }
        items = entries.ToArray();
        blocks = new Box[(items.Length + BlockSize - 1) / BlockSize];
        for (int i = 0; i < items.Length; i++)
        {
            int block = i / BlockSize;
            blocks[block] = i % BlockSize == 0 ? items[i].Bounds : blocks[block].Union(items[i].Bounds);
        }
    }

    public readonly record struct SegmentHit(int Index, Edge Edge);

    public SegmentHit? PickSegment(P cursor, double radius, IReadOnlySet<string> hidden, MeasureMode mode, int skip = -1)
    {
        var search = Box.Of(cursor);
        SegmentHit? hit = null;
        for (int block = 0; block < blocks.Length; block++)
        {
            if (!search.Overlaps(blocks[block], radius)) continue;
            int end = Math.Min(items.Length, (block + 1) * BlockSize);
            for (int j = block * BlockSize; j < end; j++)
            {
                ref readonly var item = ref items[j];
                if (j == skip || !search.Overlaps(item.Bounds, radius) || hidden.Contains(item.Layer)) continue;
                var edge = item.Edge;
                if (edge.Length <= Edge.Eps || mode == MeasureMode.Angle && (!edge.Line || item.SplineId != 0) ||
                    mode is MeasureMode.Radius or MeasureMode.Diameter && edge.Line) continue;
                double d = edge.Distance(cursor);
                if (d <= radius)
                {
                    radius = d;
                    hit = new(j, edge);
                }
            }
        }
        return hit;
    }

    public SnapPoint? Find(P cursor, double radius, IReadOnlySet<string> hidden, P? origin = null)
    {
        var search = Box.Of(cursor);
        SnapPoint? feature = null, nearest = null;
        double best = radius, projectionLimit = radius * .7;
        // Keep pair testing bounded even in a zoomed-out, very dense drawing.
        var local = new List<(Edge Edge, double Distance, int SplineId)>(32);

        void Offer(P point, SnapKind kind)
        {
            double distance = (point - cursor).Len();
            if (distance > radius) return;
            if (feature == null || distance < best - radius * 1e-9 ||
                Math.Abs(distance - best) <= radius * 1e-9 && kind < feature.Value.Kind)
            {
                best = distance;
                feature = new(point, kind);
            }
        }

        for (int i = 0; i < blocks.Length; i++)
        {
            if (!search.Overlaps(blocks[i], radius)) continue;
            int end = Math.Min(items.Length, (i + 1) * BlockSize);
            for (int j = i * BlockSize; j < end; j++)
            {
                ref readonly var item = ref items[j];
                if (!search.Overlaps(item.Bounds, radius) || hidden.Contains(item.Layer)) continue;
                var e = item.Edge;
                if (!e.Circle)
                {
                    // Internal tessellation nodes are not native endpoints.
                    if (item.SplineId == 0 || item.Start) Offer(e.A, SnapKind.Endpoint);
                    if (item.SplineId == 0 || item.End) Offer(e.B, SnapKind.Endpoint);
                    if (item.SplineId == 0) Offer(e.Point(.5), SnapKind.Midpoint);
                }
                if (!e.Line)
                {
                    Offer(e.C, SnapKind.Center);
                    foreach (var axis in Axes)
                    {
                        var p = e.C + axis * e.Radius;
                        if (e.OnArc(p)) Offer(p, SnapKind.Quadrant);
                    }
                }
                if (e.Length <= Edge.Eps) continue;
                if (origin is P start && Project(e, start) is P foot && (foot - start).Len() > Edge.Eps)
                    Offer(foot, SnapKind.Perpendicular);

                var projected = Project(e, cursor);
                double distance = projected is P q ? (q - cursor).Len() : Math.Min((cursor - e.A).Len(), (cursor - e.B).Len());
                if (distance > radius) continue;
                if (projected is P point && distance <= projectionLimit)
                {
                    nearest = new(point, SnapKind.Nearest);
                    projectionLimit = distance;
                }
                int slot = local.Count;
                while (slot > 0 && local[slot - 1].Distance > distance) slot--;
                if (slot >= 32) continue;
                if (local.Count == 32) local.RemoveAt(31);
                local.Insert(slot, (e, distance, item.SplineId));
            }
        }
        for (int i = 0; i < local.Count; i++)
        for (int j = 0; j < i; j++)
        {
            var a = local[i].Edge;
            var b = local[j].Edge;
            // Coincident curves have no unique intersection.
            if (!a.Line && !b.Line && (a.C - b.C).Len() <= Edge.Eps) continue;
            foreach (var hit in a.Hits(b))
                if (local[i].SplineId == 0 || local[i].SplineId != local[j].SplineId || !a.End(hit.Point) || !b.End(hit.Point))
                    Offer(hit.Point, SnapKind.Intersection);
        }
        return feature ?? nearest;
    }

    // Orthogonal projection on the finite primitive, never on its extension.
    static P? Project(Edge e, P p)
    {
        if (e.Line)
        {
            var d = e.B - e.A;
            double t = (p - e.A).Dot(d) / d.Dot(d);
            return t is >= 0 and <= 1 ? e.Point(t) : null;
        }
        var v = p - e.C;
        double length = v.Len();
        if (length == 0) return null;
        var radial = e.C + v * (e.Radius / length);
        return e.OnArc(radial) ? radial : null;
    }
}
