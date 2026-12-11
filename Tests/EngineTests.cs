using Doctor;
using Xunit;
using System.Text;
using System.Text.Json;
using System.Globalization;

public class EngineTests
{
    const string Header = "0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 4 0 ENDSEC 0 SECTION 2 ENTITIES ";
    const string Footer = " 0 ENDSEC 0 EOF";
    const string Line = "0 LINE 8 A 10 0 20 0 11 10 21 0";
    const string Circle = "0 CIRCLE 8 A 10 0 20 0 40 5";
    const string Arc = "0 ARC 8 A 10 0 20 0 40 5 50 0 51 180";
    const string Gap = "0 LINE 8 A 10 10 20 0 11 10 21 8 0 LINE 8 A 10 10 20 8 11 0 21 8 0 LINE 8 A 10 0 20 8 11 0 21 ";
    static byte[] Data(string body, string header = Header) => Encoding.UTF8.GetBytes((header + body + Footer).Replace(" ", "\r\n"));
    static Profile Cut => new(new() { ["A"] = Role.Cut });
    static Review Read(string body, Profile? profile = null) => new(Dxf.Parse(Data(body)), profile ?? Cut);
    static Issue[] Inspect(string data) => Read(data).Current.Check.Issues;
    [Theory]
    [InlineData(Line + " 0 LINE 8 A 10 10 20 0 11 0 21 0", "GEO-001")]
    [InlineData(Line + " 0 LINE 8 A 10 4 20 0 11 16 21 0", "GEO-002")]
    [InlineData("0 LINE 8 A 10 1 20 0 11 1 21 0", "GEO-003")]
    [InlineData("0 LINE 8 A 10 0 20 0 11 0.049 21 0", "GEO-004")]
    [InlineData(Line + " " + Gap + "0.1", "GEO-005")]
    [InlineData("0 LWPOLYLINE 8 A 90 4 70 1 10 0 20 0 10 9 20 9 10 0 20 9 10 9 20 0", "GEO-006")]
    [InlineData(Circle + " 0 CIRCLE 8 A 10 9.99 20 0 40 5", "GEO-007")]
    [InlineData(Line, "GEO-008")]
    [InlineData(Line + " 0 LINE 8 A 10 5 20 0 11 5 21 5", "GEO-010")]
    [InlineData(Line + " 31 0.00001", "GEO-011")]
    [InlineData(Arc + " 210 1", "GEO-011")]
    [InlineData("0 ARC 8 A 10 1 20 1 40 1 50 0 51 360", "GEO-012")]
    [InlineData("0 CIRCLE 8 A 10 1 20 1 40 0", "GEO-012")]
    [InlineData(Circle + " 0 CIRCLE 8 A 10 10 20 0 40 5", "GEO-015")]
    [InlineData(Circle + " 0 LINE 8 A 10 -8 20 5 11 8 21 5", "GEO-015")]
    [InlineData("0 INSERT 8 A 2 Block", "STR-002")]
    [InlineData(Circle + " 67 1", "STR-002")]
    [InlineData("0 LINE 8 A 10 NaN 20 0 11 0 21 1", "STR-004")]
    [InlineData(Circle + " 60 1", "STR-005")]
    public void Detects(string data, string code) => Assert.Contains(Inspect(data), i => i.Code == code);
    [Theory]
    [InlineData(Circle)]
    [InlineData(Circle + " 0 CIRCLE 8 A 10 10.001 20 0 40 5")]
    [InlineData(Arc + " 0 LINE 8 A 10 -5 20 0 11 5 21 0")]
    [InlineData(Arc + " 0 ARC 8 A 10 0 20 0 40 5 50 180 51 360")]
    [InlineData("0 LWPOLYLINE 8 A 90 2 70 1 10 0 20 0 42 -1 10 2 20 0 42 -1")]
    [InlineData("0 POLYLINE 8 A 70 1 0 VERTEX 10 0 20 0 42 1 0 VERTEX 10 10 20 0 42 1 0 SEQEND")]
    public void Clean(string body)
    {
        var r = Read(body);
        Assert.Empty(r.Current.Check.Issues);
        Assert.Equal(Data(body), Dxf.Write(r.Document, r.Current.State));
        Assert.True(r.Current.Check.Metrics.CutAreaMm2 > 0);
    }
    [Fact]
    public void CutLengthSumsOnlyCutLayersIncludingCurves()
    {
        var profile = new Profile(new()
        {
            ["A"] = Role.Cut, ["B"] = Role.Cut,
            ["C"] = Role.Engrave, ["D"] = Role.Construction
        });
        var body = string.Join(" ", Line, Circle, Arc.Replace("8 A", "8 B"),
            "0 LWPOLYLINE 8 B 90 2 10 0 20 0 42 1 10 4 20 0",
            Line.Replace("8 A", "8 C"), Circle.Replace("8 A", "8 D"));
        Assert.Equal(10 + 17 * Math.PI, Read(body, profile).Current.Check.Metrics.CutLengthMm!.Value, 8);
    }
    [Fact]
    public void CutLengthRequiresKnownUnitsAndCutGeometry()
    {
        var doc = Dxf.Parse(Data(Line, Header.Replace("70 4", "70 0")));
        Assert.Null(new Review(doc, Cut).Current.Check.Metrics.CutLengthMm);
        Assert.Null(Read(Line, new(new() { ["A"] = Role.Engrave })).Current.Check.Metrics.CutLengthMm);
        Assert.Null(Read(Line, Cut with { UnitMm = 10 }).Current.Check.Metrics.CutLengthMm);
        Assert.Equal(254d, new Review(doc, Cut with { UnitMm = 25.4 }).Current.Check.Metrics.CutLengthMm);
    }
    [Fact]
    public void UnitsAndRoles()
    {
        var doc = Dxf.Parse(Data(Circle, Header.Replace("70 4", "70 0")));
        var r = new Review(doc, new(new()));
        Assert.Contains(r.Current.Check.Issues, i => i.Code == "STR-001");
        Assert.Contains(r.Current.Check.Issues, i => i.Code == "STR-003");
        Assert.Equal(Status.Incomplete, r.Current.Check.Status);
        var inch = new Review(doc, Cut with
        {
            UnitMm = 25.4
        });
        Assert.Equal(10 * Math.PI * 25.4, inch.Current.Check.Metrics.LengthMm!["A"], 8);
        Assert.True(Read(Circle, Cut with
        {
            UnitMm = 10
        }).Current.Check.Incomplete);
        var other = Read(Line, Cut with
        {
            Layers = new()
            {
                ["A"] = Role.Engrave
            }
        });
        Assert.DoesNotContain(other.Current.Check.Issues, i => i.Code == "GEO-008");
    }
    [Theory]
    [InlineData(Line + " 0 LINE 8 A 10 0 20 0.001 11 10 21 0.001")]
    [InlineData(Circle + " 62 1 " + Circle + " 62 2")]
    [InlineData(Circle + " 5 AB " + Circle + " 5 BC 330 AB")]
    [InlineData(Circle + " 1001 X " + Circle + " 1001 X")]
    [InlineData(Circle + " " + Circle + " 0 SPLINE 8 A")]
    public void Unsafe(string body)
    {
        var issues = Inspect(body);
        Assert.Contains(issues, i => i.Code == "GEO-001");
        Assert.All(issues, i => Assert.Equal(ActionKind.None, i.Fix));
    }
    [Fact]
    public void Limits()
    {
        Assert.DoesNotContain(Inspect(Line + " " + Gap + "0.1001"), i => i.Code == "GEO-005");
        Assert.DoesNotContain(Inspect(Line + " " + Gap + "0.0501"), i => i.Fix == ActionKind.Close);
        Assert.DoesNotContain(Inspect("0 LINE 8 A 10 0 20 0 11 0.05 21 0"), i => i.Code == "GEO-004");
        Assert.DoesNotContain(Inspect(Line + " 0 LINE 8 A 10 0 20 0.0011 11 10 21 0.0011"), i => i.Code is "GEO-001" or "GEO-002");
        Assert.DoesNotContain(Inspect(Line + " " + Gap + "0.01 0 LINE 8 A 10 0 20 0.02 11 -2 21 2"), i => i.Fix == ActionKind.Close);
        var r = Read(Line + " " + Gap + "0.05");
        r.Apply(r.Prepare(r.Current.Check.Issues.Single(i => i.Fix == ActionKind.Close)));
        Assert.Equal(80, r.Current.Check.Metrics.CutAreaMm2);
    }
    [Fact]
    public void NewIntersectionsRejected()
    {
        var r = Read(Line + " " + Gap + "0.04 0 CIRCLE 8 A 10 0 20 0.02 40 0.01");
        Assert.Throws<InvalidOperationException>(() => r.Prepare(r.Current.Check.Issues.Single(i => i.Fix == ActionKind.Close)));
        Assert.False(r.CanUndo);
    }
    [Fact]
    public void BadInput()
    {
        Assert.Throws<InvalidDataException>(() => Dxf.Parse([0, 1]));
        Assert.Throws<InvalidDataException>(() => Dxf.Parse(Data(Line)[..^4]));
        Assert.Throws<OperationCanceledException>(() => Dxf.Parse(Data(Line), "", new(true)));
        Assert.Throws<ArgumentException>(() => Read(Line, Cut with { Near = double.NaN }));
    }
    [Fact]
    public void NestedCircles()
    {
        var r = Read(Circle + " 0 CIRCLE 8 A 10 0 20 0 40 2");
        Assert.Equal(1, r.Initial.Check.Metrics.Holes);
        Assert.Equal(21 * Math.PI, r.Initial.Check.Metrics.CutAreaMm2!.Value, 8);
    }
    [Fact]
    public void FullCycle()
    {
        string sample = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Samples/Plate.dxf"));
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(dir.FullName, "input.dxf");
            File.Copy(sample, source);
            var doc = Dxf.Open(source);
            var r = new Review(doc, new(new()
            {
                ["CUT"] = Role.Cut,
                ["MARK"] = Role.Engrave
            }));
            var plan = r.Prepare(null);
            Assert.Equal(2, plan.Changes.Length);
            Assert.Equal(19 + 14 * Math.PI, r.Initial.Check.Metrics.CutLengthMm!.Value - plan.After.Check.Metrics.CutLengthMm!.Value, 8);
            r.Apply(plan);
            Assert.Throws<InvalidOperationException>(() => r.Apply(plan));
            Assert.Throws<InvalidOperationException>(() => r.Prepare(null));
            r.Apply(r.Prepare(Assert.Single(r.Current.Check.Issues)));
            Assert.Equal(Status.Passed, r.Current.Check.Status);
            Assert.Equal(5, r.Current.Check.Metrics.Holes);
            double finalLength = r.Current.Check.Metrics.CutLengthMm!.Value;
            r.Undo();
            Assert.Equal(finalLength - .04, r.Current.Check.Metrics.CutLengthMm!.Value, 8);
            Assert.Equal(Status.Failed, r.Current.Check.Status);
            r.Redo();
            Assert.Equal(Status.Passed, r.Current.Check.Status);
            Assert.Throws<IOException>(() => Reports.Export(r, source));
            var target = Path.Combine(dir.FullName, "new.dxf");
            Assert.Equal(Status.Passed, Reports.Export(r, target).Status);
            Assert.Equal(doc.Hash, Dxf.Open(source).Hash);
            var json = JsonDocument.Parse(File.ReadAllBytes(Path.ChangeExtension(target, ".json"))).RootElement;
            Assert.Equal($"DXF Doctor {typeof(EngineTests).Assembly.GetName().Version!.ToString(3)}", json.GetProperty("Engine").GetString());
            Assert.Equal(3, json.GetProperty("Changes").GetArrayLength());
            Assert.Equal(finalLength, json.GetProperty("After").GetProperty("Metrics").GetProperty("CutLengthMm").GetDouble());
            Assert.Equal(Dxf.Open(target).Hash, json.GetProperty("Export").GetProperty("Hash").GetString());
            Assert.Throws<IOException>(() => Reports.Export(r, target));
        }
        finally { dir.Delete(true); }
    }
    [Fact]
    public void DraftOnly()
    {
        var target = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dxf");
        try
        {
            Assert.Throws<InvalidOperationException>(() => Reports.Export(Read("0 TEXT 8 A"), target, true));
            Assert.Throws<InvalidOperationException>(() => Reports.Export(Read(Line), target));
            Assert.Equal(Status.Failed, Reports.Export(Read(Line), target, true).Status);
        }
        finally { File.Delete(target); File.Delete(Path.ChangeExtension(target, ".json")); }
    }
    [Theory]
    [InlineData("0 LWPOLYLINE 8 A 90 2 70 1 10 0 20 0 42 -1 10 2 20 0 42 -1")]
    [InlineData("0 POLYLINE 8 A 70 1 0 VERTEX 10 0 20 0 42 1 0 VERTEX 10 10 20 0 42 1 0 SEQEND")]
    public void IdenticalPolylines(string poly)
    {
        var r = Read(poly + " " + poly);
        r.Apply(r.Prepare(null));
        Assert.Equal(Data(poly), Dxf.Write(r.Document, r.Current.State));
        Assert.Equal(Status.Passed, r.Current.Check.Status);
        Assert.Single(r.Current.State.Changes);
    }
    [Fact]
    public void NoPartialPolylineRemoval()
    {
        var p = "0 LWPOLYLINE 8 A 90 3 70 1 10 0 20 0 10 2 20 0 10 0 20 ";
        Assert.All(Inspect(p + "2 " + p + "4"), i => Assert.Equal(ActionKind.None, i.Fix));
    }
    [Fact]
    public void ChangedSource()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string source = Path.Combine(dir.FullName, "part.dxf"), target = Path.Combine(dir.FullName, "new.dxf");
            File.WriteAllBytes(source, Data(Circle));
            var review = new Review(Dxf.Open(source), Cut);
            File.WriteAllBytes(source, Data(Circle.Replace("40 5", "40 8")));
            Assert.Throws<IOException>(() => Reports.Export(review, target));
            Assert.False(File.Exists(target));
            Assert.False(File.Exists(Path.ChangeExtension(target, ".json")));
        }
        finally { dir.Delete(true); }
    }
    [Fact]
    public void R12Codepage()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var source = Encoding.ASCII.GetString(Data(Circle, Header.Replace("AC1027", "AC1009 9 $DWGCODEPAGE 3 ansi_1251")))
            .Replace("\r\nA\r\n", "\r\nРезка\r\n");
        var bytes = Encoding.GetEncoding(1251).GetBytes(source);
        var doc = Dxf.Parse(bytes);
        Assert.Empty(doc.Problems);
        Assert.Equal("Резка", Assert.Single(doc.Layers));
        Assert.Equal(bytes, Dxf.Write(doc, doc.Initial));
    }
    [Fact]
    public void UnknownUnitsCannotBeSilentlyOverridden()
    {
        var doc = Dxf.Parse(Data(Circle, Header.Replace("70 4", "70 2")));
        Assert.True(new Review(doc, Cut with
        {
            UnitMm = 1
        }).Initial.Check.Incomplete);
    }
    [Fact]
    public void ConstructionIsKeptOutOfCut()
    {
        var p = new Profile(new()
        {
            ["A"] = Role.Cut,
            ["B"] = Role.Construction
        });
        var r = Read(Circle + " " + Line.Replace("8 A", "8 B"), p);
        Assert.Empty(r.Current.Check.Issues);
        Assert.Equal(2, r.Current.State.Entities.Length);
    }
    [Fact]
    public void NestedIsland()
    {
        var metrics = Read(Circle + " 0 CIRCLE 8 A 10 0 20 0 40 2 0 CIRCLE 8 A 10 0 20 0 40 1").Initial.Check.Metrics;
        Assert.Equal(1, metrics.Holes);
        Assert.Equal(22 * Math.PI, metrics.CutAreaMm2!.Value, 8);
        Assert.Equal([0, 1, 2], metrics.Nesting!.Select(c => c.Depth).ToArray());
    }
    [Fact]
    public void DisablesUnsafeRepairAcrossLayers()
    {
        var r = Read(Circle + " " + Circle.Replace("8 A", "8 B"), new(new()
        {
            ["A"] = Role.Cut,
            ["B"] = Role.Cut
        }));
        Assert.Equal(ActionKind.None, Assert.Single(r.Current.Check.Issues).Fix);
    }
    [Fact]
    public void CancellationDoesNotPublishFiles()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dxf");
        Assert.Throws<OperationCanceledException>(() => Reports.Export(Read(Circle), path, false, new(true)));
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(Path.ChangeExtension(path, ".json")));
    }
    [Fact]
    public void MergeOnlyExactLines()
    {
        var a = new Edge(new(0, 0), new(10, 10));
        Assert.True(a.CanMerge(new(new(15, 15), new(5, 5))));
        Assert.False(a.CanMerge(new(new(10, 10), new(15, 15))));
        Assert.False(a.CanMerge(new(new(5, 5), new(15, 15.0000000001))));
    }
    [Fact]
    public void JobWithOnlyWarnings()
    {
        var r = Read(Circle, Cut with
        {
            Short = 32
        });
        Assert.Equal(Status.Warnings, r.Current.Check.Status);
        Assert.Equal("GEO-004", Assert.Single(r.Current.Check.Issues).Code);
    }
    [Fact]
    public void ProfilesCanForbidDraftAndRepairs()
    {
        var r = Read(Circle + " " + Circle, Cut with
        {
            Clean = false,
            Draft = false
        });
        Assert.Equal(ActionKind.None, Assert.Single(r.Current.Check.Issues).Fix);
        Assert.Throws<InvalidOperationException>(() => Reports.Export(r, Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dxf"), true));
        Assert.DoesNotContain(Read(Line + " " + Gap + "0.01", Cut with
        {
            Join = false
        }).Current.Check.Issues, i => i.Fix != ActionKind.None);
    }
}
