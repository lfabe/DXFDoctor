using Doctor;
using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using Xunit;

public class BatchTests : IDisposable
{
    readonly DirectoryInfo dir = Directory.CreateTempSubdirectory();
    public void Dispose() => dir.Delete(true);
    string FileIn(string name) => Path.Combine(dir.FullName, name);
    static Profile Cut => new(new() { ["0"] = Role.Cut, ["M"] = Role.Engrave });
    string Drawing(string name, string body, int units = 4)
    {
        var path = FileIn(name + ".dxf");
        File.WriteAllText(path, $"0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 {units} 0 ENDSEC 0 SECTION 2 ENTITIES {body} 0 ENDSEC 0 EOF".Replace(' ', '\n'));
        return path;
    }
    const string Circle = "0 CIRCLE 8 0 10 3 20 2 40 1";
    const string Body = "0 LWPOLYLINE 8 0 90 4 70 1 10 0 20 0 10 10 20 0 10 10 20 6 10 0 20 6 " + Circle;

    [Fact]
    public void GroupsTranslationsRotationsReversalAndMirrorsSeparately()
    {
        Drawing("a", Body);
        string XY(P p, int code = 10)
        {
            var t = new P(111,-87) + P.Polar(.732) * p.X + P.Polar(.732).Left() * p.Y;
            return FormattableString.Invariant($"{code} {t.X:R} {code + 10} {t.Y:R}");
        }
        P[] v = [new(10, 6),new(10, 0),new(4, 0),new(0, 0),new(0, 6)];
        Drawing("b", $"0 CIRCLE 8 0 {XY(new(3,2))} 40 1 " + string.Join(" ", v.Select((p,i) =>
            $"0 LINE 8 0 {XY(p)} {XY(v[(i + 1) % v.Length],11)}")));
        Drawing("c", Body.Replace("10 3 20 2","10 7 20 2"));
        Drawing("d", Body.Replace("10 3 20 2","10 4 20 2"));
        Drawing("e", Body + " 0 LINE 8 M 10 2 20 4 11 6 21 4");
        var rows = Batch.Load([dir.FullName], Cut);
        Assert.All(rows, i => Assert.True(i.Ready));
        var matches = PartMatcher.Find(rows);
        Assert.Equal(3, matches.Count);
        Assert.Equal("№1 А", matches[rows[0]]);
        Assert.Equal("№1 А", matches[rows[1]]);
        Assert.Equal("№1 Б", matches[rows[2]]);
    }

    [Fact]
    public void ComparesPhysicalSizeAndRecognizesCircularArcPairs()
    {
        Drawing("mm", "0 CIRCLE 8 0 10 15 20 12 40 25.4");
        Drawing("inch", "0 CIRCLE 8 0 10 0 20 0 40 1", 1);
        Drawing("arc", "0 ARC 8 0 10 0 20 0 40 25.4 50 0 51 180 0 ARC 8 0 10 0 20 0 40 25.4 50 180 51 360");
        Drawing("wrong", "0 CIRCLE 8 0 10 15 20 12 40 1");
        var matches = PartMatcher.Find(Batch.Load([dir.FullName],Cut));
        Assert.Equal(3, matches.Count);
        Assert.DoesNotContain(matches.Keys, i => i.Name == "wrong.dxf");
    }

    [Fact]
    public void IsolatesUnreadableFilesAndPreservesPartialTotals()
    {
        var path = Drawing("part", Body);
        File.WriteAllText(FileIn("bad.dxf"), "broken");
        Drawing("other", "0 CIRCLE 8 B 10 3 20 2 40 1");
        var rows = Batch.Load([dir.FullName, path, FileIn("readme.txt")], new(new()));
        Assert.Equal(3,rows.Length);
        Assert.Single(rows, r => r.Error != null);
        var part = Assert.Single(rows, r => r.Pending);
        Assert.False(part.Ready);
        var initial = BatchTotals.Of(rows);
        Assert.Equal(1, initial.Area.Known);
        Assert.Equal(3, initial.Length.Total);
        Assert.Null(initial.Mass.Value);
        part.Review!.Sheet = new("Сталь",7850,3);
        part.ConfirmCut();
        Assert.True(part.Ready);
        Assert.Equal((60-Math.PI)*7850*3/1e9, BatchTotals.Of(rows).Mass.Value!.Value, 10);
        Assert.Equal(1, Batch.Export(rows, FileIn("out")));
        Assert.Throws<IOException>(() => Batch.Export(rows, dir.FullName));
        Assert.Single(Directory.GetFiles(FileIn("out"),"*.dxf"));
    }

    [Fact]
    public void PreviewsOnlyEligibleFilesAndNeverOverwrites()
    {
        var a = Drawing("one", Circle + " " + Circle);
        var b = Drawing("two", Circle);
        var original = File.ReadAllBytes(a);
        var rows = Batch.Load([a,b], new(new()));
        Assert.Empty(Batch.Preview(rows,false));
        foreach (var row in rows) row.ConfirmCut();
        var plans = Batch.Preview(rows,false);
        Assert.Single(plans);
        Assert.False(rows[0].Ready);
        Assert.Empty(Batch.Preview(rows,true));
        Batch.Apply(plans);
        Assert.True(rows[0].Changed);
        Assert.True(rows[0].Ready);
        Assert.Throws<InvalidOperationException>(() => Batch.Apply(plans));
        var outDir = FileIn("out");
        Assert.Equal(2,Batch.Export(rows,outDir));
        Assert.False(rows[0].Changed);
        Assert.Equal(2,Batch.Export(rows,outDir));
        Assert.Equal(4,Directory.GetFiles(outDir,"*.dxf").Length);
        Assert.Equal(4,Directory.GetFiles(outDir,"*.json").Length);
        rows[0].Undo();
        Assert.False(rows[0].Ready);
        Assert.Equal(original,File.ReadAllBytes(a));
    }

    [Fact]
    public void ChangedSourceInvalidatesAllPendingPlansAndOnlyItsOwnExport()
    {
        var a = Drawing("first", Circle+" "+Circle);
        var b = Drawing("second", Circle+" "+Circle);
        var rows = Batch.Load([a,b], Cut);
        var plans = Batch.Preview(rows,false);
        File.AppendAllText(b,"\n");
        Assert.Throws<IOException>(() => Batch.Apply(plans));
        Assert.All(rows, r => Assert.False(r.Changed));
        Batch.Apply([plans[0]]);
        File.AppendAllText(a,"\n");
        Assert.Equal(0, Batch.Export(rows,FileIn("out")));
        Assert.Contains("Ошибка",rows[0].Output);
    }

    [Fact]
    public void ExcelUsesNumericCellsAndLiteralFileNames()
    {
        var rows = Batch.Load([Drawing("=1+1", Circle)], Cut);
        var file = FileIn("test.xlsx");
        BatchWorkbook.Save(file, rows);
        Assert.Throws<IOException>(() => BatchWorkbook.Save(file,rows));
        using var zip = ZipFile.OpenRead(file);
        Assert.NotNull(zip.GetEntry("xl/worksheets/sheet2.xml"));
        using var stream = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = XDocument.Load(stream);
        var s = xml.Root!.Name.Namespace;
        Assert.Empty(xml.Descendants(s+"f"));
        Assert.Contains(xml.Descendants(s+"t"), n => n.Value == "=1+1.dxf");
        var length = xml.Descendants(s+"c").Single(c => (string?)c.Attribute("r")=="G2").Value;
        Assert.Equal(Math.Tau,double.Parse(length,CultureInfo.InvariantCulture),8);
    }

    [Fact]
    public void OptimizationPreviewsOnlyEligibleFilesAndPreservesDfmAndUndo()
    {
        string vertex = Body.Replace("90 4", "90 5").Replace("10 10 20 0", "10 5 20 0 10 10 20 0");
        var rows = Batch.Load([Drawing("segments",vertex), Drawing("unchanged",Body),
            Drawing("broken", Circle+" "+Circle)], new Profile(new()) { Dfm = DfmProfile.Example });
        Assert.Empty(Batch.Preview(rows,false,optimization:new()));
        foreach (var row in rows) row.ConfirmCut();
        var plans = Batch.Preview(rows,false,optimization:new());
        var target = Assert.Single(plans).Item;
        Assert.False(target.Changed);
        Batch.Apply(plans);
        Assert.True(target.Changed);
        Assert.Equal(5,target.Check!.Metrics.Segments);
        Assert.Contains(target.Check.Issues, i => i.Code == "DFM-001");
        Assert.Equal(2,Batch.Export(rows,FileIn("out")));
        Assert.Throws<InvalidOperationException>(() => Batch.Apply(plans));
        target.Undo();
        Assert.Equal(6,target.Check.Metrics.Segments);
    }

    [Fact]
    public void CancellationStopsBeforeWriting()
    {
        var rows = Batch.Load([Drawing("a",Circle)],Cut);
        var ct = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => Batch.Load([dir.FullName],Cut,ct:ct));
        Assert.Throws<OperationCanceledException>(() => PartMatcher.Find(rows,ct));
        Assert.Throws<OperationCanceledException>(() => BatchWorkbook.Save(FileIn("test.xlsx"),rows,ct));
        Assert.Single(dir.GetFiles());
    }
}
