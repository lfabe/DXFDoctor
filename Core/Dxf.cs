using System.Text;
using System.Globalization;
using System.Security.Cryptography;
using static System.Math;

namespace Doctor;

public static partial class Dxf
{
    const int MaxBytes = 64 * 1024 * 1024;
    public static void VerifySource(Document doc)
    {
        if (string.IsNullOrEmpty(doc.Path))
            return;
        using var file = File.OpenRead(doc.Path);
        if (file.Length != doc.Source.Length || Convert.ToHexString(SHA256.HashData(file)) != doc.Hash)
            throw new IOException("Исходный DXF изменился на диске. Откройте его заново.");
    }
    public static Document Open(string path, CancellationToken ct = default)
    {
        using var f = File.OpenRead(path);
        if (f.Length > MaxBytes)
            throw new InvalidDataException("Лимит файла — 64 МиБ.");
        var bytes = new byte[f.Length];
        f.ReadExactly(bytes);
        return Parse(bytes, Path.GetFullPath(path), ct);
    }
    public static Document Parse(byte[] bytes, string path = "", CancellationToken ct = default)
    {
        if (bytes.Length > MaxBytes || bytes.Contains((byte)0))
            throw new InvalidDataException("Ожидается текстовый DXF размером до 64 МиБ.");
        // Latin1 is a reversible byte view. Decode names only, never transcode the drawing.
        var src = Encoding.Latin1.GetString(bytes);
        int pos = src.StartsWith("ï»¿", StringComparison.Ordinal) ? 3 : 0;
        string Read(out int end)
        {
            int start = pos;
            if (start >= src.Length)
                throw new InvalidDataException("Оборванная пара DXF.");
            int next = src.IndexOf('\n', pos);
            pos = next < 0 ? src.Length : next + 1;
            end = next < 0 ? pos : next;
            if (end > start && src[end - 1] == '\r')
                end--;
            if (end - start > 65536)
                throw new InvalidDataException("Слишком длинная строка DXF.");
            return src[start..end].Trim();
        }
        var tags = new List<Tag>();
        while (pos < src.Length)
        {
            ct.ThrowIfCancellationRequested();
            int start = pos;
            var key = Read(out _);
            if (key == "" && pos == src.Length)
                break;
            if (tags.Count >= 2_000_000 || !int.TryParse(key, out int code) || code is < 0 or > 1071)
                throw new InvalidDataException($"STR-004 · Неверный код или превышен лимит на строке {2 * tags.Count + 1}.");
            int offset = pos;
            var value = Read(out int end);
            tags.Add(new(code, value, start, offset, end));
        }
        Tag[] t = tags.ToArray();
        if (t.Length < 4 || t[^1] is not { Code: 0, Value: "EOF" })
            throw new InvalidDataException("STR-004 · Нет завершающей записи EOF.");
        var issues = new List<Issue>();
        var entities = new List<Entity>();
        var header = new Dictionary<string, string>();
        var references = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var handles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string section = "";
        int first = -1, last = -1;
        for (int i = 0; i < t.Length; i++)
        {
            var (k, v, _, _, _) = t[i];
            if (k is >= 320 and <= 369 or >= 390 and <= 399 or 480 or 481 or 1005)
                references.Add(v.TrimStart('0'));
            if (k == 0 && v == "SECTION")
            {
                if (section != "" || i + 1 >= t.Length || t[i + 1].Code != 2)
                    throw new InvalidDataException("Неверная структура SECTION.");
                section = t[i + 1].Value;
                if (section == "ENTITIES")
                {
                    if (first != -1)
                        throw new InvalidDataException("Повторная секция ENTITIES.");
                    first = i + 2;
                }
            }
            else if (k == 0 && v == "ENDSEC")
            {
                if (section == "ENTITIES")
                    last = i;
                section = "";
            }
            else if (section == "HEADER" && k == 9 && i + 1 < t.Length)
            {
                if (v is "$ACADVER" or "$INSUNITS" or "$DWGCODEPAGE")
                {
                    if (!header.TryAdd(v, t[i + 1].Value) || v == "$INSUNITS" && t[i + 1].Code != 70)
                        issues.Add(new("STR-004", Level.Incomplete, "Противоречивый заголовок " + v));
                }
            }
            else if (k == 0 && v == "EOF" && i < t.Length - 1)
                throw new InvalidDataException("Данные после EOF.");
        }
        if (first < 0 || first > last || section != "")
            throw new InvalidDataException("STR-004 · Не найдена полная секция ENTITIES.");
        var ver = header.GetValueOrDefault("$ACADVER", "—");
        if (ver is not ("AC1009" or "AC1012" or "AC1014" or "AC1015" or "AC1018" or "AC1021" or "AC1024" or "AC1027" or "AC1032"))
            issues.Add(new("STR-002", Level.Incomplete, "Неизвестная версия DXF " + ver));
        var unitCode = header.GetValueOrDefault("$INSUNITS", "0");
        double? units = unitCode switch
        {
            "1" => 25.4,
            "4" => 1,
            "5" => 10,
            "6" => 1000,
            _ => null
        };
        if (units == null && unitCode != "0")
            issues.Add(new("STR-001", Level.Incomplete, "Не поддерживается код единиц " + unitCode));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string page = header.GetValueOrDefault("$DWGCODEPAGE", "ANSI_1251").ToUpperInvariant();
        var modern = string.CompareOrdinal(ver, "AC1021") >= 0;
        Encoding enc = modern ? new UTF8Encoding(false, true) : Encoding.GetEncoding(page == "ANSI_1252" ? 1252 : 1251);
        if (!modern && page is not ("ANSI_1251" or "ANSI_1252") && bytes.Any(b => b >= 128))
            issues.Add(new("STR-002", Level.Incomplete, "Неизвестная кодировка " + page));
        var splines = new SplineReader(units, ct);
        int stop = first;
        int count = 0;
        while (stop < last)
        {
            ct.ThrowIfCancellationRequested();
            if (t[stop].Code == 999)
            {
                stop++;
                continue;
            }
            if (t[stop].Code != 0)
                throw new InvalidDataException("STR-004 · Нарушена структура ENTITIES.");
            int start = stop;
            string type = t[start].Value;
            var parts = new List<Tag[]>();
            do
            {
                int begin = stop++;
                while (stop < last && t[stop].Code != 0)
                    stop++;
                parts.Add(t[begin..stop]);
            } while (type == "POLYLINE" && parts[^1][0].Value != "SEQEND" && stop < last && t[stop].Value is "VERTEX" or "SEQEND");
            int id = entities.Count + 1;
            if (id > 200000 || issues.Count > 50000)
                throw new InvalidDataException("Превышен лимит объектов или замечаний.");
            var head = parts[0];
            string layer = enc.GetString(Encoding.Latin1.GetBytes(head.FirstOrDefault(z => z.Code == 8)?.Value ?? "0"));
            string handle = head.FirstOrDefault(z => z.Code == 5)?.Value ?? "";
            bool edit = true;
            void Problem(string code, string message, P? p = null)
            {
                issues.Add(new(code, Level.Incomplete, message, p, [id]));
                edit = false;
            }
            var edges = new List<Edge>();
            SplineMeasure? spline = null;
            try
            {
                if (layer.Length is 0 or > 255 || head.Count(z => z.Code == 8) > 1)
                    Problem("STR-004", "Некорректное имя слоя");
                foreach (var part in parts)
                {
                    if (part.Count(z => z.Code == 5) > 1)
                        Problem("STR-004", "Несколько идентификаторов");
                    foreach (var h in part.Where(z => z.Code == 5))
                        if (!ulong.TryParse(h.Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var numeric)
                            || numeric == 0 || !handles.Add(numeric.ToString("X")))
                            Problem("STR-004", "Некорректный или повторный идентификатор " + h.Value);
                    if (part.Any(z => z.Code is 30 or 31 or 38 or 39 or 210 or 220 && Number(z.Value) != 0
                        || z.Code == 230 && Number(z.Value) != 1))
                        Problem("GEO-011", "Ненулевая Z, толщина или изменённая нормаль");
                }
                if (Num(head, 67, 0) != 0 || head.Any(z => z.Code == 410 && !z.Value.Equals("Model", StringComparison.OrdinalIgnoreCase)))
                    Problem("STR-002", "Объект пространства листа");
                if (head.Any(z => z.Code == 60 && z.Value != "0"))
                    Problem("STR-005", "Скрытый объект");
                switch (type)
                {
                    case "LINE":
                        edges.Add(new(XY(head), XY(head, 11)));
                        break;
                    case "CIRCLE":
                    case "ARC":
                        {
                            var c = XY(head);
                            var r = Num(head, 40);
                            double a = 0, s = Tau;
                            if (type == "ARC")
                            {
                                a = Num(head, 50) * PI / 180;
                                s = Edge.Mod((Num(head, 51) - Num(head, 50)) * PI / 180);
                            }
                            if (r <= Edge.Eps || s * r <= Edge.Eps || type == "ARC" && s >= Tau)
                                Problem("GEO-012", "Недопустимый радиус или угол", c);
                            else
                            {
                                var p = c + P.Polar(a) * r;
                                edges.Add(new(p, type == "ARC" ? c + P.Polar(a + s) * r : p, c, r, s));
                            }
                            break;
                        }
                    case "SPLINE":
                        if (edit) spline = splines.Read(head, edges);
                        break;
                    case "LWPOLYLINE":
                    case "POLYLINE":
                        {
                            bool lw = type == "LWPOLYLINE";
                            var flags = Num(head, 70, 0);
                            if (flags is not (0 or 1 or 128 or 129))
                                Problem("STR-002", "Сетка, 3D или сглаженная полилиния");
                            if (parts.Any(part => part.Any(z => z.Code is 40 or 41 or 43 && Number(z.Value) != 0)))
                                Problem("STR-005", "Полилиния ненулевой ширины");
                            var vertices = new List<(P p, double bulge)>();
                            if (lw)
                            {
                                for (int j = 1; j < head.Length;)
                                {
                                    if (head[j].Code != 10)
                                    {
                                        j++;
                                        continue;
                                    }
                                    int from = j++;
                                    while (j < head.Length && head[j].Code != 10)
                                        j++;
                                    var data = head[from..j];
                                    vertices.Add((XY(data), Num(data, 42, 0)));
                                }
                                if (Num(head, 90) != vertices.Count)
                                    throw new FormatException();
                            }
                            else
                            {
                                if (parts[^1][0].Value != "SEQEND")
                                    throw new FormatException();
                                foreach (var v in parts.Skip(1).SkipLast(1))
                                {
                                    if (Num(v, 70, 0) != 0)
                                        Problem("STR-002", "Специальный флаг VERTEX");
                                    vertices.Add((XY(v), Num(v, 42, 0)));
                                }
                            }
                            if (vertices.Count < 2)
                                throw new FormatException();
                            for (int j = 0; j < vertices.Count - 1 + ((int)flags & 1); j++)
                            {
                                var (a, k) = vertices[j];
                                var b = vertices[(j + 1) % vertices.Count].p;
                                var e = Edge.Bulge(a, b, k);
                                if (k != 0 && (!(e.Radius > Edge.Eps) || !double.IsFinite(e.Radius) || e.Radius > 1e9))
                                    Problem("GEO-012", "Вырожденная дуга полилинии", a);
                                else
                                    edges.Add(e);
                            }
                            break;
                        }
                    default:
                        P? anchor = null;
                        if (head.Count(z => z.Code == 10) == 1 && head.Count(z => z.Code == 20) == 1)
                            anchor = XY(head);
                        Problem("STR-002", "Не поддерживается " + type, anchor);
                        break;
                }
            }
            catch (SplineProblem problem)
            {
                Problem(problem.Code, problem.Message, problem.At);
                edges.Clear();
            }
            catch (FormatException)
            {
                Problem("STR-004", "Отсутствует или некорректно задан параметр " + type);
                edges.Clear();
            }
            count += edges.Count;
            if (count > 300000)
                throw new InvalidDataException("Превышен лимит сегментов.");
            // A polyline is eligible only for whole-record deduplication.
            bool poly = type is "LWPOLYLINE" or "POLYLINE";
            edit &= (poly || type is "LINE" or "ARC" or "CIRCLE")
                && parts.All(part => part.All(z => z.Code == 5 ? !references.Contains(z.Value.TrimStart('0')) :
                    z.Code is 0 or 8 or 6 or 10 or 20 or 30 or 39 or 48 or 60 or 62 or 67 or 100
                    or 210 or 220 or 230 or 330 or 370 or 410 or 420 or 430 or 440 or 999
                    || type == "LINE" && z.Code is 11 or 21 or 31
                    || poly && z.Code is 38 or 41 or 42 or 43 or 66 or 70 or 90
                    || type != "LINE" && z.Code == 40 || type == "ARC" && z.Code is 50 or 51));
            string attr = edit ? string.Join("\n", parts.SelectMany(part => part).Where(z => z.Code != 5 && (poly || z.Code is not (10 or 20 or 11 or 21 or 40 or 50 or 51)))
                .Select(z => $"{z.Code}:{z.Value}")) : "";
            entities.Add(new(id, type, layer, handle, edges.ToArray(), start, stop, attr, edit) { Spline = spline });
        }
        if (entities.Select(o => o.Layer).Distinct().Take(1025).Count() > 1024)
            throw new InvalidDataException("Превышен лимит 1024 слоёв.");
        if (entities.Count == 0)
            issues.Add(new("STR-005", Level.Incomplete, "Нет объектов в ENTITIES"));
        return new(path, Convert.ToHexString(SHA256.HashData(bytes)), ver, units, enc.WebName, src, t, entities.ToArray(), issues.ToArray());
    }

    static double Number(string v) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
        && Abs(x) <= 1e9 ? x : throw new FormatException();
    static double Num(Tag[] part, int code, double? fallback = null)
    {
        double? n = null;
        foreach (var tag in part)
        if (tag.Code == code)
            n = n == null ? Number(tag.Value) : throw new FormatException();
        return n ?? fallback ?? throw new FormatException();
    }
    static P XY(Tag[] p, int x = 10) => new(Num(p, x), Num(p, x + 10));

    public static byte[] Write(Document doc, State state)
    {
        var keep = state.Entities.ToDictionary(o => o.Id);
        var result = new StringBuilder();
        int cursor = 0;
        var added = state.Entities.Where(o => o.Id > doc.Original.Length).ToArray();
        var strokes = added.Length == 0 ? "" : MarkRecords.Prepare(doc, added, result, ref cursor);
        foreach (var old in doc.Original)
        {
            if (!keep.TryGetValue(old.Id, out var current))
            {
                result.Append(doc.Source, cursor, doc.Tags[old.Start].Offset - cursor);
                cursor = doc.Tags[old.End].Offset;
            }
            else if (old != current)
            {
                if (old.Editable && current.Replacement is string replacement)
                {
                    result.Append(doc.Source, cursor, doc.Tags[old.Start].Offset - cursor).Append(replacement);
                    cursor = doc.Tags[old.End].Offset;
                    continue;
                }
                if (!old.Editable || old.Type != "LINE")
                    throw new InvalidOperationException("Изменён защищённый объект.");
                var e = current.Edges.Single();
                foreach (var t in doc.Tags[old.Start..old.End])
                {
                    double? val = t.Code switch
                    {
                        10 => e.A.X,
                        20 => e.A.Y,
                        11 => e.B.X,
                        21 => e.B.Y,
                        _ => null
                    };
                    if (val == null || val == Number(t.Value))
                        continue;
                    result.Append(doc.Source, cursor, t.DataStart - cursor).Append(val.Value.ToString("R", CultureInfo.InvariantCulture));
                    cursor = t.DataEnd;
                }
            }
        }
        if (added.Length != 0)
        {
            int end = doc.Tags[doc.Original[^1].End].Offset;
            result.Append(doc.Source, cursor, end - cursor).Append(strokes);
            cursor = end;
        }
        result.Append(doc.Source, cursor, doc.Source.Length - cursor);
        return Encoding.Latin1.GetBytes(result.ToString());
    }
}
