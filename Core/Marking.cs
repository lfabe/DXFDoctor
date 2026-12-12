namespace Doctor;

public enum MarkDirection { Auto, Horizontal, Vertical }

public sealed record MarkInfo(string Text, double HeightMm, double MarginMm, bool Vertical, P Center, double LengthMm);

public sealed record Marking(string Template = "{file}", double HeightMm = 4, double MarginMm = 2,
    MarkDirection Direction = MarkDirection.Auto, int Start = 1, P? CenterMm = null)
{
    public const string Layer = "DD_MARK";
    public Edge[] Sample(string file) => StrokeFont.Draw(Expand(file, 0), HeightMm);

    public string Expand(string file, int index)
    {
        if (Start is < 1 or > 999999 || index is < 0 or >= Batch.MaxFiles ||
            !double.IsFinite(HeightMm) || HeightMm is < 1 or > 100 ||
            !double.IsFinite(MarginMm) || MarginMm is < 0 or > 100 ||
            !Enum.IsDefined(Direction) || CenterMm is P p && (!double.IsFinite(p.X) || !double.IsFinite(p.Y)))
            throw new ArgumentException("Высота 1–100 мм, отступ 0–100 мм, первый номер 1–999999. Проверьте координаты.");
        string text = Template.Replace("{n}", (Start + index).ToString("D3"))
            .Replace("{file}", Path.GetFileNameWithoutExtension(file)).Trim().ToUpperInvariant();
        if (text.Length is 0 or > 80) throw new ArgumentException("Нужно от 1 до 80 символов. Сократите шаблон или используйте {n}.");
        return text;
    }

    public Preview Prepare(Review r, int index = 0, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var before = r.Current;
        var m = before.Check.Metrics;
        if (before.Check.Incomplete || before.Check.Blocking || m.Nesting == null || m.CutBounds is not Box bounds ||
            r.Profile.Scale(r.Document) is not double mm)
            throw new InvalidOperationException("Для маркировки нужны проверенные замкнутые контуры резки.");
        if (r.Profile.Of(Layer) != Role.Engrave || before.State.Entities.Any(o => o.Layer.Equals(Layer, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Слой DD_MARK уже занят. Отмените маркировку или выберите исходный DXF.");

        string text = Expand(r.Document.Path, index);
        var strokes = StrokeFont.Draw(text, HeightMm / mm);
        var extent = strokes.Select(e => e.Bounds()).Aggregate((a,b) => a.Union(b));
        var barriers = before.State.Entities.Where(o => r.Profile.Of(o.Layer) is Role.Cut or Role.Engrave)
            .SelectMany(o => o.Edges.Select(e => (Edge: e, Bounds: e.Bounds(), Cut: r.Profile.Of(o.Layer) == Role.Cut))).ToArray();
        int budget = 20000000;
        bool Fits(Box box)
        {
            ct.ThrowIfCancellationRequested();
            if ((budget -= barriers.Length) < 0)
                throw new InvalidOperationException("Исчерпан лимит поиска. Задайте центр надписи вручную.");
            var a = new P(box.L, box.B);
            var b = new P(box.R, box.B);
            var c = new P(box.R, box.T);
            var d = new P(box.L, box.T);
            Edge[] sides = [new(a,b), new(b,c), new(c,d), new(d,a)];
            // An entire hole or an engraving stroke can be inside the rectangle
            // without crossing any of its four sides.
            foreach (var (edge, limit, _) in barriers)
            {
                if (!box.Overlaps(limit, Edge.Eps)) continue;
                if (box.Overlaps(Box.Of(edge.A), Edge.Eps) || sides.Any(s => Measurements.Gap(s, edge).Length <= Edge.Eps))
                    return false;
            }
            // With no boundary in the rectangle, parity at one point suffices.
            // Retry ambiguous tangencies and hits on contour vertices.
            foreach (double slope in new[] { .1324717957, -.714212, 1.375635 })
            {
                var ray = new Edge(box.Center, box.Center + new P(bounds.Width * 2 + 1, (bounds.Width * 2 + 1) * slope));
                bool inside = false, uncertain = false;
                foreach (var (edge, limit, cut) in barriers)
                {
                    if (!cut || !limit.Overlaps(ray.Bounds(), Edge.Eps)) continue;
                    foreach (var (point, tangent) in ray.Hits(edge))
                    {
                        if (tangent || edge.End(point)) { uncertain = true; break; }
                        inside = !inside;
                    }
                    if (uncertain) break;
                }
                if (!uncertain) return inside;
            }
            return false;
        }

        var margin = MarginMm / mm + Edge.Eps * 4;
        var directions = Direction switch
        {
            MarkDirection.Vertical => new[] { true },
            MarkDirection.Horizontal => [false],
            _ => [false, true]
        };
        foreach (bool vertical in directions)
        {
            double w = (vertical ? extent.Height : extent.Width) / 2 + margin;
            double h = (vertical ? extent.Width : extent.Height) / 2 + margin;
            if (2*w > bounds.Width || 2*h > bounds.Height) continue;
            foreach (var center in Centers(bounds, w, h, mm))
            {
                if (center.X - w < bounds.L - Edge.Eps || center.X + w > bounds.R + Edge.Eps ||
                    center.Y - h < bounds.B - Edge.Eps || center.Y + h > bounds.T + Edge.Eps) continue;
                if (!Fits(new(center.X-w, center.Y-h, center.X+w, center.Y+h))) continue;
                P Place(P p)
                {
                    var local = p - extent.Center;
                    return center + (vertical ? local.Left() : local);
                }
                var added = strokes.Select((s, i) => new Entity(r.Document.Original.Length + i + 1,
                    "LINE", Layer, "", [new(Place(s.A), Place(s.B))], -1, -1, "", false)).ToArray();
                // Parse generated records with the same decoder as normal input, keeping
                // stable logical IDs even when prior repairs removed some source records.
                var data = Dxf.Write(r.Document, new([.. before.State.Entities, .. added], []));
                var parsed = Dxf.Parse(data, ct: ct);
                if (parsed.Problems.Length != 0 || parsed.Original.Length != before.State.Entities.Length + added.Length)
                    throw new InvalidDataException("Повторное чтение не подтвердило маркировку.");
                for (int i = 0; i < added.Length; i++)
                {
                    var o = parsed.Original[before.State.Entities.Length + i];
                    added[i] = added[i] with { Attributes = o.Attributes, Handle = o.Handle };
                }
                var info = new MarkInfo(text, HeightMm, MarginMm, vertical, center, strokes.Sum(e => e.Length) * mm);
                var change = new Change(ActionKind.Mark, "MARK-001", added.Select(e => e.Id).ToArray(), null,
                    null, center, 0, $"«{text}» · {(vertical ? "90°" : "0°")} · {info.LengthMm:0.###} мм") { Mark = info };
                State state = new([.. before.State.Entities, .. added], [.. before.State.Changes, change]);
                var check = Inspector.Run(r.Document, state, r.Profile, ct);
                if (check.Blocking || check.Incomplete || check.Metrics.CutAreaMm2 != m.CutAreaMm2 ||
                    check.Metrics.CutLengthMm != m.CutLengthMm || check.Metrics.Holes != m.Holes ||
                    check.Issues.Any(i => i.Ids?.Any(id => id > r.Document.Original.Length) == true && i.Code != "GEO-004"))
                    throw new InvalidOperationException("Повторная проверка не подтвердила маркировку без новых дефектов.");
                return new(before, new(state, check), [change]);
            }
        }
        throw new InvalidOperationException("Нет места для надписи с заданным отступом. Измените центр, высоту или текст.");
    }

    IEnumerable<P> Centers(Box bounds, double halfWidth, double halfHeight, double mm)
    {
        if (CenterMm is P p) { yield return p * (1/mm); yield break; }
        yield return bounds.Center;
        // Deterministic coarse-to-fine search from the centre to the four edges.
        for (int n = 1; n <= 32; n *= 2)
        for (int y = -n; y <= n; y++)
        for (int x = -n; x <= n; x++)
        {
            if ((x & 1) == 0 && (y & 1) == 0) continue;
            yield return bounds.Center + new P((bounds.Width / 2 - halfWidth) * x / n,
                (bounds.Height / 2 - halfHeight) * y / n);
        }
    }
}
