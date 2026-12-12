using Doctor;
using System.Text;
using System.Text.Json;
using Xunit;

public class OptimizationTests
{
    const string First = "0 LINE 5 A 8 C 10 0 20 0 11 5 21 0";
    const string Second = "0 LINE 5 B 8 C 10 10 20 0 11 5 21 0";
    const string Sides = "0 LINE 8 C 10 10 20 0 11 10 21 6 0 LINE 8 C 10 10 20 6 11 0 21 6 0 LINE 8 C 10 0 20 6 11 0 21 0";
    const string Light = "0 LWPOLYLINE 5 A 8 C 62 7 90 5 70 1 10 0 20 0 10 5 20 0 10 10 20 0 42 1 10 10 20 6 10 0 20 6";
    const string Mark = "0 LINE 8 M 10 1 20 1 11 2 21 1 0 LINE 8 M 10 2 20 1 11 3 21 1";
    static Profile Cut => new(new() { ["C"] = Role.Cut, ["M"] = Role.Engrave });
    static byte[] Bytes(string body, int units = 4) =>
        Encoding.ASCII.GetBytes($"0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 {units} 0 ENDSEC 0 SECTION 2 ENTITIES {body} 0 ENDSEC 0 EOF".Replace(' ','\n'));
    static Review Open(string body, int units = 4) => new(Dxf.Parse(Bytes(body, units)), Cut);
    static string Segments(params P[] points)
        => string.Join(" ", points.Select((a,i) =>
        {
            var b = points[(i+1)%points.Length];
            return FormattableString.Invariant($"0 LINE 5 {i+1:X} 330 1FF 100 AcDbEntity 8 C 62 7 100 AcDbLine 10 {a.X:R} 20 {a.Y:R} 30 0 11 {b.X:R} 21 {b.Y:R} 31 0");
        }));

    [Fact]
    public void ExactJoinWorksAcrossSeamAndUndoRecreatesSource()
    {
        string source = $"{Second} {Sides} {First} {Mark}";
        var r = Open(source);
        var initial = r.Current;
        var plan = r.Optimize(new())!;
        Assert.Same(initial, r.Current);
        var change = Assert.Single(plan.Changes);
        Assert.Equal("OPT-001", change.Rule);
        Assert.Equal(0, change.DeviationMm);
        Assert.Equal(1, change.SavedSegments);
        Assert.Equal(32, plan.After.Check.Metrics.CutLengthMm);
        Assert.Equal(60, plan.After.Check.Metrics.CutAreaMm2);
        Assert.Equal(2, plan.After.Check.Metrics.EngravingLengthMm);
        Assert.Equal(6, plan.After.Check.Metrics.Segments);
        r.Apply(plan);
        Assert.Throws<InvalidOperationException>(() => r.Apply(plan));
        Assert.Null(r.Optimize(new()));
        r.Undo();
        Assert.Equal(Bytes(source), Dxf.Write(r.Document, r.Current.State));
        r.Redo();
        Assert.Same(plan.After, r.Current);
    }

    [Fact]
    public void AttributesReferencesAndTinyEndpointGapsAreRespected()
    {
        foreach (string second in new[] { Second.Replace("8 C","8 C 62 3"), Second + " 1001 PROTECTED",
            Second + " 330 A", Second.Replace("11 5 ", "11 5.000000001 ") })
            Assert.Null(Open($"{First} {second} {Sides}").Optimize(new(.1)));
    }

    [Theory]
    [InlineData(4, .02)]
    [InlineData(1, .508)]
    public void MillimetreBudgetIsInclusiveAndCannotAccumulate(int unit, double limit)
    {
        var r = Open(Segments(new(0,0),new(5,.02),new(10,0),new(10,6),new(0,6)), unit);
        Assert.Null(r.Optimize(new()));
        Assert.Null(r.Optimize(new(limit - .001)));
        var plan = r.Optimize(new(limit))!;
        Assert.Equal(limit, Assert.Single(plan.Changes).DeviationMm, 10);
        r.Apply(plan);
        Assert.Throws<InvalidOperationException>(() => r.Optimize(new(limit)));
        r.Undo();
        Assert.NotNull(r.Optimize(new(limit)));
    }

    [Fact]
    public void KeepsBulgeAndFlagsInLightPolyline()
    {
        var r = Open(Light);
        Assert.Null(r.Optimize(new(Polylines:false)));
        var plan = r.Optimize(new())!;
        Assert.Equal("OPT-002", Assert.Single(plan.Changes).Rule);
        r.Apply(plan);
        var entity = Assert.Single(Dxf.Parse(Dxf.Write(r.Document,r.Current.State)).Original);
        Assert.Equal(4,entity.Edges.Length);
        Assert.Equal(r.Document.Original[0].Edges[2],entity.Edges[1]);
        Assert.Contains("62:7",entity.Attributes);
        Assert.Contains("90:4",entity.Attributes);
        Assert.Contains("70:1",entity.Attributes);
    }

    [Fact]
    public void TolerantPassAfterExactPolylineUsesOriginalIndices()
    {
        var body = Light.Replace("90 5", "90 6").Replace("10 10 20 6 10 0", "10 10 20 6 10 5 20 6.01 10 0");
        var r = Open(body);
        r.Apply(r.Optimize(new())!);
        Assert.Equal(5,r.Current.Check.Metrics.Segments);
        r.Apply(r.Optimize(new(.02))!);
        var result = Dxf.Parse(Dxf.Write(r.Document,r.Current.State));
        Assert.Equal(4, result.Original[0].Edges.Length);
        Assert.Contains("90:4",result.Original[0].Attributes);
        Assert.Equal(2,r.Current.State.Changes.Length);
    }

    [Fact]
    public void LegacyVertexRecordsRetainHandlesAndSequenceEnd()
    {
        var body = "0 POLYLINE 8 C 66 1 70 1 0 VERTEX 5 A 8 C 10 0 20 0 0 VERTEX 5 B 8 C 10 5 20 0 " +
            "0 VERTEX 5 C 8 C 10 10 20 0 0 VERTEX 5 D 8 C 10 10 20 6 0 VERTEX 5 E 8 C 10 0 20 6 0 SEQEND 8 C";
        var r = Open(body);
        var plan = r.Optimize(new())!;
        var reopened = Dxf.Parse(Dxf.Write(r.Document,plan.After.State));
        Assert.Equal(4,Assert.Single(reopened.Original).Edges.Length);
        Assert.Contains("SEQEND",reopened.Source);
        Assert.Contains("5\nC\n",reopened.Source);
        Assert.DoesNotContain("5\nB\n",reopened.Source);
        Assert.Null(Open(body.Replace("5 B","5 B 62 3")).Optimize(new()));
    }

    [Fact]
    public void SimplificationCannotSwallowAHole()
    {
        var r = Open(Segments(new(0,0),new(5,-.3),new(10,0),new(10,6),new(0,6))+" 0 CIRCLE 8 C 10 5 20 -0.15 40 0.05");
        Assert.Equal(1,r.Current.Check.Metrics.Holes);
        Assert.Throws<InvalidOperationException>(() => r.Optimize(new(.4)));
        Assert.False(r.CanUndo);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void FullCircleNeedsOptInAndChecksChordInteriors(int sign)
    {
        var points = Enumerable.Range(0,32).Select(i => P.Polar(i * sign * Math.Tau / 32) * 10).ToArray();
        var r = Open(Segments(points));
        Assert.Null(r.Optimize(new(.01,Curves:true)));
        Assert.Null(r.Optimize(new(.05)));
        var plan = r.Optimize(new(.05,Curves:true))!;
        Assert.InRange(Assert.Single(plan.Changes).DeviationMm, .048, .05);
        var entity = Assert.Single(plan.After.State.Entities);
        Assert.Equal("CIRCLE",entity.Type);
        Assert.Equal("1",entity.Handle);
        Assert.Contains("62:7",entity.Attributes);
        Assert.Contains("100:AcDbCircle",entity.Attributes);
        Assert.Equal(100 * Math.PI,plan.After.Check.Metrics.CutAreaMm2!.Value,8);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void AnalyticArcSurvivesExportAndVerification(int sign)
    {
        var points = Enumerable.Range(0,17).Select(i => P.Polar(i * sign * Math.PI / 16) * 10).ToArray();
        var r = Open(Segments(points));
        var plan = r.Optimize(new(.05,Curves:true))!;
        Assert.Equal("OPT-003", Assert.Single(plan.Changes).Rule);
        r.Apply(plan);
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(dir.FullName,"arc.dxf");
            var result = Reports.Export(r,file);
            Assert.Equal(Status.Passed,result.Status);
            var arc = Assert.Single(Dxf.Open(file).Original, e => e.Type == "ARC");
            Assert.Contains("100:AcDbArc",arc.Attributes);
            Assert.Equal(Math.PI,arc.Edges.Single().Sweep,9);
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.ChangeExtension(file,".json")));
            var change = json.RootElement.GetProperty("Changes")[0];
            Assert.Equal(.05,change.GetProperty("ToleranceMm").GetDouble());
            Assert.Equal(15,change.GetProperty("SavedSegments").GetInt32());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void RecognizesSegmentedFilletBetweenTangentLines()
    {
        var arc = Enumerable.Range(0, 9).Select(i => P.Polar(Math.PI * i / 16) * 10);
        var r = Open(Segments([new(10,-20), .. arc, new(-20,10), new(-20,-20)]));
        var plan = r.Optimize(new(.05, Curves:true))!;
        Assert.Equal("OPT-003", Assert.Single(plan.Changes).Rule);
        Assert.Equal(5, plan.After.Check.Metrics.Segments);
        Assert.Equal(10, Assert.Single(plan.After.State.Entities, e => e.Type == "ARC").Edges[0].Radius, 8);
    }

    [Fact]
    public void DisabledForIncompleteInvalidOrCancelledDrawings()
    {
        Assert.Throws<InvalidOperationException>(() => Open(First).Optimize(new()));
        Assert.Throws<InvalidOperationException>(() => Open(Light,0).Optimize(new()));
        Assert.Throws<ArgumentException>(() => Open(Light).Optimize(new(double.NaN)));
        Assert.Throws<ArgumentException>(() => Open(Light).Optimize(new(-1)));
        Assert.Throws<ArgumentException>(() => Open(Light).Optimize(new(Curves:true)));
        Assert.Throws<OperationCanceledException>(() => Open(Light).Optimize(new(), new CancellationToken(true)));
    }
}
