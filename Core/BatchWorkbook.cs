using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Doctor;

// SpreadsheetML with inline text (including untrusted file names) and numeric measurements.
public static class BatchWorkbook
{
    static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    static readonly XNamespace Package = "http://schemas.openxmlformats.org/package/2006/relationships";
    static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    public static void Save(string path, IReadOnlyList<BatchItem> rows, CancellationToken ct = default)
    {
        if (!path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) || rows.Count == 0)
            throw new ArgumentException("Выберите файлы и укажите имя .xlsx.");
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                void Write(string name, XElement xml)
                {
                    ct.ThrowIfCancellationRequested();
                    using var stream = zip.CreateEntry(name).Open();
                    xml.Save(stream, SaveOptions.DisableFormatting);
                }
                static XElement Link(int id, string type, string target) => new(Package + "Relationship",
                    new XAttribute("Id", $"rId{id}"), new XAttribute("Type", $"{Rel}/{type}"), new XAttribute("Target", target));
                static XElement Part(string name, string type) => new(Types + "Override",
                    new XAttribute("PartName", "/xl/" + name),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml." + type + "+xml"));
                Write("[Content_Types].xml", new(Types + "Types",
                    new XElement(Types + "Default", new XAttribute("Extension", "rels"),
                        new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                    Part("workbook.xml", "sheet.main"), Part("styles.xml", "styles"),
                    Part("worksheets/sheet1.xml", "worksheet"), Part("worksheets/sheet2.xml", "worksheet")));
                Write("_rels/.rels", new(Package + "Relationships", Link(1, "officeDocument", "xl/workbook.xml")));
                Write("xl/_rels/workbook.xml.rels", new(Package + "Relationships",
                    Link(1, "worksheet", "worksheets/sheet1.xml"), Link(2, "worksheet", "worksheets/sheet2.xml"),
                    Link(3, "styles", "styles.xml")));
                Write("xl/workbook.xml", new(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", Rel),
                    new XElement(S + "sheets", new[] { "Детали", "Сводка" }.Select((title, i) =>
                        new XElement(S + "sheet", new XAttribute("name", title), new XAttribute("sheetId", i + 1),
                            new XAttribute(Rel + "id", $"rId{i + 1}"))))));
                Write("xl/styles.xml", XElement.Parse($"""
                    <styleSheet xmlns="{S}">
                      <numFmts count="1"><numFmt numFmtId="164" formatCode="#,##0.000"/></numFmts>
                      <fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font></fonts>
                      <fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF00776E"/></patternFill></fill></fills>
                      <borders count="1"><border/></borders>
                      <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
                      <cellXfs count="3">
                        <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
                        <xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/>
                        <xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
                      </cellXfs>
                      <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
                    </styleSheet>
                    """));
                var details = new List<object?[]> {
                    new object[] { "Файл", "Проверка", "Совпадение", "Слой 0", "Ширина, мм", "Высота, мм", "Резка, мм",
                        "Гравировка, мм", "Площадь, мм²", "Отверстия", "Врезки", "Материал", "Толщина, мм", "Плотность, кг/м³",
                        "Масса, кг", "Изменения", "Замечания", "Исходный путь", "Экспорт", "Профиль DFM", "Оборудование", "DFM", "Предупреждения DFM",
                        "Сегменты", "Убрано оптимизацией", "Макс. отклонение при оптимизации, мм" }
                };
                foreach (var item in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    var data = item.Stats;
                    var sheet = item.Review?.Sheet;
                    var optimized = item.Review?.Current.State.Changes.Where(c => c.Kind == ActionKind.Optimize).ToArray();
                    details.Add([item.Name, item.StatusText, item.Match, item.Pending ? "Резка (предварительно)" : null,
                        data?.WidthMm, data?.HeightMm, item.Length, item.Check?.Metrics.EngravingLengthMm, item.Area,
                        item.Check?.Metrics.Holes, item.Pierces, sheet?.Material, sheet?.ThicknessMm, sheet?.DensityKgM3,
                        item.Mass, item.Review?.Current.State.Changes.Length, item.Notes, item.Path, item.Output,
                        item.Review?.Profile.Dfm?.Name, item.Review?.Profile.Dfm?.Machine, item.DfmStatus,
                        string.Join("\n", item.Check?.Issues.Where(i => i.IsDfm).Select(i => $"{i.Code} {i.Text} {i.Measurement}") ?? []),
                        item.Check?.Metrics.Segments, optimized?.Sum(c => c.SavedSegments), optimized?.Max(c => (double?)c.DeviationMm)]);
                }
                Write("xl/worksheets/sheet1.xml", Sheet(details, [40,20,18,26,17,17,18,20,21,14,12,30,17,22,16,14,60,65,65,32,24,21,70,16,26,44], true));
                var totals = BatchTotals.Of(rows);
                object?[] Total(string label, BatchSum s) => [label, s.Value, s.Known, rows.Count];
                Write("xl/worksheets/sheet2.xml", Sheet([
                    ["Показатель", "Значение", "Учтено файлов", "Всего файлов"],
                    Total("Длина резки, мм", totals.Length), Total("Площадь, мм²", totals.Area),
                    Total("Масса, кг", totals.Mass), Total("Врезки (оценка)", totals.Pierces),
                    ["Предварительная роль слоя", rows.Count(r => r.Pending)],
                    ["Готовы к экспорту", rows.Count(r => r.Ready)],
                    ["Проверка DFM включена", rows.Count(r => r.Review?.Profile.Dfm != null)],
                    ["Файлы с замечаниями DFM", rows.Count(r => r.Check?.Issues.Any(i => i.IsDfm) == true)],
                    ["Убрано сегментов оптимизацией", rows.Sum(r => r.Review?.Current.State.Changes.Sum(c => c.SavedSegments))],
                    ["Каждый файл учтён отдельно. А и Б — зеркальные варианты одной группы."],
                    ["Пропуски исключены из сумм. Длина включает геометрию с ошибками."]
                ], [35,24,21,21], false));
            }
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, path);
        }
        finally { File.Delete(tmp); }
    }

    static XElement Sheet(List<object?[]> rows, int[] widths, bool filter)
    {
        var data = new XElement(S + "sheetData");
        for (int i = 0; i < rows.Count; i++)
        {
            var row = new XElement(S + "row", new XAttribute("r", i + 1), new XAttribute("ht", i == 0 ? 26 : 19),
                new XAttribute("customHeight", 1));
            for (int j = 0; j < rows[i].Length; j++)
            {
                var value = rows[i][j];
                if (value == null) continue;
                var cell = new XElement(S + "c", new XAttribute("r", $"{(char)('A' + j)}{i + 1}"),
                    new XAttribute("s", i == 0 ? 1 : value is double && j != 25 ? 2 : 0));
                if (value is string text)
                {
                    var safe = new string(text.Where(XmlConvert.IsXmlChar).Take(32767).ToArray());
                    cell.Add(new XAttribute("t", "inlineStr"), new XElement(S + "is", new XElement(S + "t", safe)));
                }
                else cell.Add(new XElement(S + "v", Convert.ToString(value, CultureInfo.InvariantCulture)));
                row.Add(cell);
            }
            data.Add(row);
        }
        return new(S + "worksheet", new XElement(S + "sheetViews", new XElement(S + "sheetView",
            new XAttribute("workbookViewId", 0), new XElement(S + "pane", new XAttribute("ySplit", 1),
                new XAttribute("topLeftCell", "A2"), new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))),
            new XElement(S + "cols", widths.Select((w, i) => new XElement(S + "col", new XAttribute("min", i + 1),
                new XAttribute("max", i + 1), new XAttribute("width", w), new XAttribute("customWidth", 1)))), data,
            filter ? new XElement(S + "autoFilter", new XAttribute("ref", $"A1:{(char)('A' + widths.Length - 1)}{rows.Count}")) : null);
    }
}
