using System.Globalization;
using System.Text;

namespace Doctor;

internal static class MarkRecords
{
    // Reserve handles globally, including object references and the next handle
    // advertised in HEADER. Existing records and their identifiers stay intact.
    public static string Prepare(Document doc, Entity[] marks, StringBuilder output, ref int cursor)
    {
        var tags = doc.Tags;
        bool modern = doc.Version != "AC1009";
        ulong next = 1;
        Tag? seed = null;
        int table = -1;
        for (int i = 1; i < tags.Length; i++)
        {
            var t = tags[i];
            if (t.Code is 5 or 105 or >= 320 and <= 369 or >= 390 and <= 399 or 480 or 481 or 1005)
            {
                if (tags[i - 1] is { Code: 9, Value: "$HANDSEED" }) seed = t;
                if (ulong.TryParse(t.Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong n))
                    next = Math.Max(next, checked(n + 1));
            }
            if (t is { Code: 2, Value: "LAYER" } && tags[i - 1] is { Code: 0, Value: "TABLE" }) table = i;
            if (t.Code == 2 && t.Value.Equals(Marking.Layer, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Слой DD_MARK уже существует. Используйте исходный файл без маркировки.");
        }
        string Handle() => checked(next++).ToString("X");
        List<(int Start, int End, string Value)> edits = [];
        if (table >= 0)
        {
            int first = Array.FindIndex(tags, table, t => t.Code == 0);
            int end = Array.FindIndex(tags, table, t => t is { Code: 0, Value: "ENDTAB" });
            if (first < 0 || end < first) throw new InvalidDataException("Повреждена таблица слоёв.");
            var header = tags[table..first];
            if (header.FirstOrDefault(t => t.Code == 70) is Tag count)
            {
                int size = tags[first..end].Count(t => t is { Code: 0, Value: "LAYER" });
                edits.Add((count.DataStart, count.DataEnd, (size + 1).ToString(CultureInfo.InvariantCulture)));
            }
            var parent = header.FirstOrDefault(t => t.Code == 5)?.Value;
            string owner = parent == null ? "" : $"330\n{parent}\n";
            string layer = modern ? $"5\n{Handle()}\n{owner}100\nAcDbSymbolTableRecord\n100\nAcDbLayerTableRecord\n" : "";
            edits.Add((tags[end].Offset, tags[end].Offset,
                $"0\nLAYER\n{layer}2\n{Marking.Layer}\n70\n0\n62\n4\n6\nCONTINUOUS\n"));
        }
        var original = doc.Original[0];
        var space = tags[original.Start..original.End].FirstOrDefault(t => t.Code == 330)?.Value;
        var lines = new StringBuilder();
        foreach (var mark in marks)
        {
            if (mark.Layer != Marking.Layer || mark.Type != "LINE" || mark.Edges is not [{ Line: true } edge])
                throw new InvalidOperationException("Некорректный штрих маркировки.");
            lines.Append("0\nLINE\n5\n").Append(Handle()).Append('\n');
            if (modern && space != null) lines.Append("330\n").Append(space).Append('\n');
            if (modern) lines.Append("100\nAcDbEntity\n");
            lines.Append("8\n").Append(Marking.Layer).Append('\n');
            if (modern) lines.Append("100\nAcDbLine\n");
            lines.Append(FormattableString.Invariant($"10\n{edge.A.X:R}\n20\n{edge.A.Y:R}\n30\n0\n11\n{edge.B.X:R}\n21\n{edge.B.Y:R}\n31\n0\n"));
        }
        if (seed != null) edits.Add((seed.DataStart, seed.DataEnd, next.ToString("X")));
        foreach (var edit in edits.OrderBy(e => e.Start))
        {
            if (edit.Start < cursor || edit.End > tags[original.Start].Offset)
                throw new InvalidDataException("Нестандартный порядок секций DXF.");
            output.Append(doc.Source, cursor, edit.Start - cursor).Append(edit.Value);
            cursor = edit.End;
        }
        return lines.ToString();
    }
}
