using System.Globalization;
using System.Text;

namespace Doctor;

// Only rewrite vertex groups we can account for. Everything outside these
// groups is copied byte-for-byte from the original Latin-1 view of the DXF.
internal static class OptimizedRecords
{
    public static string? Polyline(Document doc, Entity entity, HashSet<int> removed)
    {
        var tags = doc.Tags;
        bool lw = entity.Type == "LWPOLYLINE";
        int start = entity.Start, end = entity.End;
        var vertices = Enumerable.Range(start + 1, end - start - 1)
            .Where(i => lw ? tags[i].Code == 10 : tags[i].Code == 0 && tags[i].Value == "VERTEX").ToArray();
        if (vertices.Length - removed.Count < 2) return null;
        int cursor = tags[start].Offset;
        var output = new StringBuilder();
        if (lw)
        {
            int count = Array.FindIndex(tags, start, vertices[0] - start, t => t.Code == 90);
            if (count < 0) return null;
            output.Append(doc.Source, cursor, tags[count].DataStart - cursor)
                .Append((vertices.Length - removed.Count).ToString(CultureInfo.InvariantCulture));
            cursor = tags[count].DataEnd;
        }
        int tail = lw ? end : Array.FindIndex(tags, vertices[^1], end - vertices[^1], t => t.Code == 0 && t.Value == "SEQEND");
        if (tail < 0) return null;
        string? vertexAttributes = null;
        for (int i = 0; i < vertices.Length; i++)
        {
            int a = vertices[i], b = i + 1 < vertices.Length ? vertices[i + 1] : tail;
            if (!lw)
            {
                var attributes = string.Join("\n", tags[a..b].Where(t => t.Code is not (5 or 10 or 20 or 42))
                    .Select(t => $"{t.Code}:{t.Value}"));
                vertexAttributes ??= attributes;
                if (vertexAttributes != attributes) return null;
            }
            if (!removed.Contains(i)) continue;
            if (lw && tags[a..b].Any(t => t.Code is not (10 or 20 or 40 or 41 or 42))) return null;
            output.Append(doc.Source, cursor, tags[a].Offset - cursor);
            cursor = tags[b].Offset;
        }
        return output.Append(doc.Source, cursor, tags[end].Offset - cursor).ToString();
    }

    public static string? Curve(Document doc, Entity source, Edge arc)
    {
        var tags = doc.Tags[source.Start..source.End];
        if (tags.Any(t => t.Code == 100 && t.Value is not ("AcDbEntity" or "AcDbLine"))) return null;
        var output = new StringBuilder();
        string newline = doc.Source[tags[0].DataEnd] == '\r' ? "\r\n" : "\n";
        void Pair(int code, string value) => output.Append(code.ToString(CultureInfo.InvariantCulture).PadLeft(3))
            .Append(newline).Append(value).Append(newline);
        void Number(int code, double value) => Pair(code, value.ToString("R", CultureInfo.InvariantCulture));
        Pair(0, arc.Circle ? "CIRCLE" : "ARC");
        for (int i = 1; i < tags.Length; i++)
        {
            var t = tags[i];
            if (t.Code is 10 or 20 or 30 or 11 or 21 or 31) continue;
            if (t.Code == 100 && t.Value == "AcDbLine") Pair(100, "AcDbCircle");
            else output.Append(doc.Source, t.Offset, doc.Tags[source.Start + i + 1].Offset - t.Offset);
        }
        Number(10, arc.C.X);
        Number(20, arc.C.Y);
        Number(30, 0);
        Number(40, arc.Radius);
        if (!arc.Circle)
        {
            if (tags.Any(t => t.Code == 100)) Pair(100, "AcDbArc");
            Number(50, Edge.Mod(Edge.Angle(arc.A - arc.C)) * 180 / Math.PI);
            Number(51, Edge.Mod(Edge.Angle(arc.B - arc.C)) * 180 / Math.PI);
        }
        return output.ToString();
    }
}
