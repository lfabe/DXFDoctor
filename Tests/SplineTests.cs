using System.Text;
using System.Text.Json;
using Doctor;
using Xunit;

public class SplineTests
{
    const string Header = "0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 4 0 ENDSEC 0 SECTION 2 ENTITIES ";
    const string Quadratic = "0 SPLINE 8 A 70 8 71 2 72 6 73 3 74 0 40 0 40 0 40 0 40 1 40 1 40 1 ";
    const string Points = "10 10 20 0 30 0 10 10 20 10 30 0 10 0 20 10 30 0";
    const string Weights = "41 1 41 0.7071067811865476 41 1 ";
    const string Quarter = "0 SPLINE 5 2F 330 17 100 AcDbEntity 8 A 100 AcDbSpline 70 4 71 2 72 6 73 3 74 0 " +
        "40 0.0 40 0.0 40 0.0 40 1.0 40 1.0 40 1.0 " + Weights + Points;
    const string Sides = "0 LINE 8 A 10 0 20 0 11 10 21 0 0 LINE 8 A 10 0 20 10 11 0 21 0";
    const string Fit = "0 SPLINE 8 A 70 0 71 3 72 0 73 0 74 3 11 0 21 0 31 0 11 1 21 1 31 0 11 2 21 0 31 0";
    const string Circle = "0 CIRCLE 8 A 10 -5 20 -5 40 2";
    const string Periodic = "0 SPLINE 8 A 70 3 71 2 72 9 73 6 74 0 " +
        "40 0 40 1 40 2 40 3 40 4 40 5 40 6 40 7 40 8 " +
        "10 30 20 0 10 40 20 0 10 40 20 10 10 30 20 10 10 30 20 0 10 40 20 0";
    static byte[] Data(string body, string header = Header) =>
        Encoding.UTF8.GetBytes((header + body + " 0 ENDSEC 0 EOF").Replace(" ", "\r\n"));
    static Profile Cut => new(new() { ["A"] = Role.Cut, ["B"] = Role.Engrave });
    static Review Read(string body, Profile? p = null) => new(Dxf.Parse(Data(body)), p ?? Cut);

    [Fact]
    public void RationalQuarterCircleJoinsLinesAndUsesActualLengthAndArea()
    {
        var r = Read(Quarter + " " + Sides);
        var check = r.Current.Check;
        Assert.False(check.Incomplete);
        Assert.False(check.Blocking);
        var spline = r.Document.Original[0];
        Assert.False(spline.Editable);
        Assert.True(spline.Edges.Length > 2);
        Assert.All(spline.Edges, e => Assert.Equal(10, e.A.Len(), 9));
        Assert.Equal(new P(10, 0), spline.Edges[0].A);
        Assert.Equal(new P(0, 10), spline.Edges[^1].B);
        Assert.Equal(0, check.Metrics.FreeEnds);
        Assert.Equal(1, check.Metrics.Components);
        Assert.Equal(20 + 5 * Math.PI, check.Metrics.CutLengthMm!.Value, 8);
        Assert.Equal(25 * Math.PI, check.Metrics.CutAreaMm2!.Value, 8);
        Assert.Equal(3, Assert.Single(check.Metrics.Nesting!).Objects.Length);
        Assert.Contains(check.Issues, i => i is { Code: "GEO-013", Level: Level.Warning });
        Assert.Null(r.Optimize(new(0.1, true, true)));
    }

    [Fact]
    public void ReversedTraversalSubtractsTheAreaOfANestedSplineHole()
    {
        var check = Read("0 CIRCLE 8 A 10 0 20 0 40 25 " +
            "0 LINE 8 A 10 10 20 0 11 0 21 0 0 LINE 8 A 10 0 20 0 11 0 21 10 " + Quarter).Current.Check;
        Assert.Equal(1, check.Metrics.Holes);
        Assert.Equal(600 * Math.PI, check.Metrics.CutAreaMm2!.Value, 8);
    }

    [Fact]
    public void UnclampedPeriodicSplineUsesItsActiveKnotRangeOnly()
    {
        // Uniform periodic quadratic through the midpoints of a square's sides.
        // Each span has length 5 + 5*asinh(1)/sqrt(2); four corners omit 4*(25/6).
        var r = Read(Periodic);
        var e = r.Document.Original[0].Edges;
        Assert.NotEmpty(e);
        Assert.Equal(new P(35, 0), e[0].A);
        Assert.Equal(e[0].A, e[^1].B);
        var m = r.Current.Check.Metrics;
        Assert.Equal(0, m.FreeEnds);
        Assert.Equal(32.46450480280461, m.CutLengthMm!.Value, 8);
        Assert.Equal(250.0 / 3, m.CutAreaMm2!.Value, 8);
    }

    [Fact]
    public void NonUniformCubicAndFitMetadataDoNotReplaceTheControlFrame()
    {
        // Independent integration of the two cubic spans, knots -3, -1 and 4.
        string cubic = "0 SPLINE 8 B 70 0 71 3 72 9 73 5 74 2 42 1e-7 43 1e-7 44 1e-10 " +
            "40 -3 40 -3 40 -3 40 -3 40 -1 40 4 40 4 40 4 40 4 " +
            "10 10 20 0 10 11 20 3 10 13 20 -2 10 16 20 7 10 17 20 0 " +
            "11 10 21 0 11 17 21 0";
        var check = new Review(Dxf.Parse(Data(Circle + " " + cubic, Header.Replace("70 4", "70 1"))), Cut).Current.Check;
        Assert.False(check.Incomplete);
        Assert.False(check.Blocking);
        Assert.Equal(2, check.Metrics.FreeEnds);
        Assert.Equal(11.383389448276544 * 25.4, check.Metrics.EngravingLengthMm!.Value, 8);
        Assert.Equal(4 * Math.PI * 25.4, check.Metrics.CutLengthMm!.Value, 8);
        Assert.Equal(check.Metrics.EngravingLengthMm, check.Metrics.LengthMm!["B"]);
    }

    [Fact]
    public void OpenSCurveWhoseMiddleLiesOnItsChordStillBendsBothWays()
    {
        var r = Read("0 SPLINE 8 A 70 8 71 3 72 8 73 4 74 0 210 0 220 0 230 1 " +
            "40 0 40 0 40 0 40 0 40 1 40 1 40 1 40 1 10 0 20 0 10 1 20 1 10 2 20 -1 10 3 20 0",
            Cut with { Short = .5 });
        var check = r.Current.Check;
        Assert.Equal(2, check.Metrics.FreeEnds);
        Assert.Equal(2, check.Issues.Count(i => i.Code == "GEO-008"));
        Assert.DoesNotContain(check.Issues, i => i.Code is "GEO-004" or "GEO-001");
        Assert.InRange(check.Metrics.CutBounds!.Value.T, .2876, .289);
        Assert.InRange(check.Metrics.CutBounds!.Value.B, -.289, -.2876);
        Assert.True(check.Metrics.CutLengthMm > 3);
    }

    [Fact]
    public void ClosedSplineWithRepeatedInteriorKnotsIsNotClosedByAnExtraChord()
    {
        string square = "0 SPLINE 8 A 70 9 71 2 72 12 73 9 74 0 " +
            "40 0 40 0 40 0 40 1 40 1 40 2 40 2 40 3 40 3 40 4 40 4 40 4 " +
            "10 0 20 0 10 5 20 0 10 10 20 0 10 10 20 5 10 10 20 10 10 5 20 10 10 0 20 10 10 0 20 5 10 0 20 0";
        var m = Read(square).Current.Check.Metrics;
        Assert.Equal(40, m.CutLengthMm!.Value, 9);
        Assert.Equal(100, m.CutAreaMm2!.Value, 9);
        Assert.Equal(0, m.FreeEnds);
    }

    [Fact]
    public void SelfIntersectionIsNotSuppressedInsideASingleSpline()
    {
        var c = Read("0 SPLINE 8 A 70 9 71 1 72 7 73 5 74 0 40 0 40 0 40 1 40 2 40 3 40 4 40 4 " +
            "10 0 20 0 10 4 20 4 10 0 20 4 10 4 20 0 10 0 20 0").Current.Check;
        Assert.Contains(c.Issues, i => i.Code == "GEO-006" && i.At == new P(2, 2));
        Assert.Null(c.Metrics.CutAreaMm2);
    }

    [Fact]
    public void FitOnlyIsIdentifiedAndNeverPricedAsAStraightPolylineOrPartialCut()
    {
        var r = Read(Fit + " " + Circle);
        Assert.True(r.Current.Check.Incomplete);
        Assert.Contains(r.Document.Problems, i => i.Code == "STR-002" &&
            i.Text.Contains("SPLINE") && i.Text.Contains("контрольн") && i.At == new P(0, 0));
        Assert.Empty(r.Document.Original[0].Edges);
        Assert.Null(r.Current.Check.Metrics.CutLengthMm);
        Assert.False(r.Current.Check.Metrics.LengthMm?.ContainsKey("A") ?? false);
        Assert.Null(r.Current.Check.Metrics.CutAreaMm2);
        var engraving = Read(Fit.Replace("8 A", "8 B") + " " + Circle).Current.Check.Metrics;
        Assert.Equal(4 * Math.PI, engraving.CutLengthMm);
        Assert.Null(engraving.EngravingLengthMm);
    }

    public static IEnumerable<object[]> Invalid()
    {
        foreach (var bad in new[]
        {
            Quadratic.Replace("71 2", "71 0") + Points,
            Quadratic.Replace("71 2", "71 2.1") + Points,
            Quadratic.Replace("72 6", "72 5") + Points,
            Quadratic.Replace("73 3", "73 4") + Points,
            Quadratic.Replace("74 0", "74 1") + Points,
            Quadratic.Replace("70 8", "70 9") + Points,
            Quadratic.Replace("70 8", "70 2") + Points,
            Quadratic.Replace("40 1 40 1", "40 1 40 0") + Points,
            Quadratic.Replace("40 1", "40 0") + Points,
            Quadratic + Points.Replace("20 10 30 0", "30 0"),
            Quadratic + Points.Replace("30 0", "30 .1"),
            Quadratic + Points + " 12 1 22 2 32 .2",
            Quadratic + Points + " 220 1",
            Quadratic + Points + " 210 0 220 0 230 1 230 1",
            Quadratic + Points + " 11 1 21 1 31 0",
            Quarter.Replace(Weights, "41 1 41 .5 "),
            Quarter.Replace(Weights, "41 1 41 0 41 1 "),
            Quarter.Replace(Weights, "41 1 41 -1 41 1 "),
            Quarter.Replace(Weights, "41 1 41 NaN 41 1 "),
            "0 SPLINE 8 A 70 0 71 1 72 6 73 4 74 0 40 0 40 0 40 1 40 1 40 2 40 2 " +
                "10 0 20 0 10 1 20 0 10 2 20 0 10 3 20 0"
        }) yield return [bad];
    }

    [Theory, MemberData(nameof(Invalid))]
    public void BadSplineHasNoPartialSegmentsOrLayerTotal(string bad)
    {
        var r = Read(Circle + " " + bad);
        Assert.True(r.Current.Check.Incomplete);
        Assert.Empty(r.Document.Original[1].Edges);
        Assert.Null(r.Current.Check.Metrics.CutLengthMm);
        Assert.Contains(r.Document.Problems, i => i.Code is "STR-004" or "GEO-011" or "GEO-012");
    }

    [Fact]
    public void SecondCrossingBesideSharedEndpointCannotPassAsASimpleJoin()
    {
        // y = 1.002 t² - .002 t, x = 100 t: another root at x=0.199600798…
        var c = Read(Quadratic + "10 0 20 0 10 50 20 -0.001 10 100 20 1 " +
            "0 LINE 8 A 10 100 20 1 11 100 21 0 0 LINE 8 A 10 100 20 0 11 0 21 0").Current.Check;
        Assert.Contains(c.Issues, i => i.Code is "GEO-006" or "GEO-014" && i.Level == Level.Error);
        Assert.Null(c.Metrics.CutAreaMm2);
    }

    [Fact]
    public void BlankIncludesSplineExtremumEvenWhenThePreviewChordIsFlat()
    {
        // Thin plate with a 0.0004 mm bulge at the top of the upper edge.
        var c = Read(Quadratic + "10 0 20 0 10 50 20 .0008 10 100 20 0 " +
            "0 LINE 8 A 10 100 20 0 11 100 21 -.01 0 LINE 8 A 10 100 20 -.01 11 0 21 -.01 " +
            "0 LINE 8 A 10 0 20 -.01 11 0 21 0").Current.Check;
        Assert.False(c.Blocking);
        Assert.InRange(c.Metrics.CutBounds!.Value.T, .0004, .001);
        var stats = ProductionStats.Calculate(c, 1, null);
        Assert.Equal(1.0266666666666666, c.Metrics.CutAreaMm2!.Value, 9);
        Assert.InRange(stats.UtilizationPercent!.Value, 94, 100);
    }

    [Fact]
    public void TranslatedHighDegreeCurveDoesNotLoseQuadraturePrecision()
    {
        // Integral of the rational Bernstein polynomial, independently evaluated.
        string body = "0 SPLINE 8 B 70 4 71 25 72 52 73 26 74 0 " +
            string.Concat(Enumerable.Repeat("40 0 ", 26)) + string.Concat(Enumerable.Repeat("40 1 ", 26)) +
            string.Concat(Enumerable.Range(0, 26).Select(i => i % 3 == 0 ? "41 2 " : "41 1 ")) +
            string.Join(" ", Enumerable.Range(0, 26).Select(i => $"10 {10000 + i} 20 {i % 2 * 10}"));
        var c = Read(Circle + " " + body).Current.Check;
        Assert.False(c.Incomplete);
        Assert.Equal(34.3090239737485, c.Metrics.EngravingLengthMm!.Value, 8);
    }

    [Fact]
    public void ConflictingScaleNeverReportsASplineLength()
    {
        var c = Read(Quarter + " " + Sides, Cut with { UnitMm = 1000 }).Current.Check;
        Assert.True(c.Incomplete);
        Assert.Null(c.Metrics.CutLengthMm);
        Assert.Null(c.Metrics.LengthMm);
    }

    [Fact]
    public void ManualScaleForUnitlessCurvePreservesItsMeasureAndModel()
    {
        var doc = Dxf.Parse(Data(Quarter + " " + Sides, Header.Replace("70 4", "70 0")));
        var c = new Review(doc, Cut with { UnitMm = 1000 }).Current.Check;
        Assert.False(c.Incomplete);
        Assert.False(c.Blocking);
        Assert.Equal((20 + 5 * Math.PI) * 1000, c.Metrics.CutLengthMm!.Value, 7);
        Assert.Equal(25 * Math.PI * 1e6, c.Metrics.CutAreaMm2!.Value, 4);
    }

    [Fact]
    public void EngravingSplineDoesNotInvalidateCircularCutDfm()
    {
        var c = Read(Circle + " " + Quarter.Replace("8 A", "8 B"), Cut with { Dfm = new("Limits", Hole: 2) }).Current.Check;
        Assert.DoesNotContain(c.Issues, i => i.Code == "DFM-000");
    }

    [Fact]
    public void TangentBetweenDyadicSamplesCannotBeDeclaredClear()
    {
        // y = x - x²/10 and its tangent at x=10/3. No dyadic chord touches the line.
        string parabola = Quadratic + "10 0 20 0 10 5 20 5 10 10 20 0";
        string tangent = "0 LINE 8 A 10 0 20 1.111111111111111 11 10 21 4.444444444444444";
        var c = Read(parabola + " " + tangent, Cut with { Near = 0, ClosedCut = false }).Current.Check;
        Assert.Contains(c.Issues, i => i.Code == "GEO-014" && i.Level == Level.Error);
        Assert.True(c.Blocking);
    }

    [Fact]
    public void NativeSplinesNeverClaimAnalyticDfmOrLineAngleMeasurements()
    {
        var review = Read(Quarter + " " + Sides);
        var c = review.WithDfm(new("Limits", InsideRadius: 1)).Current.Check;
        Assert.Contains(c.Issues, i => i.Code == "DFM-000" && i.Text.Contains("SPLINE"));
        var item = review.Document.Original[0];
        Assert.NotEmpty(item.Edges);
        var snap = new MeasureSnap([item]);
        var cursor = item.Edges[item.Edges.Length / 2].A;
        Assert.Null(snap.PickSegment(cursor, .1, new HashSet<string>(), MeasureMode.Angle));
        Assert.NotEqual(SnapKind.Endpoint, snap.Find(cursor, .1, new HashSet<string>())?.Kind);
        Assert.Equal(SnapKind.Endpoint, snap.Find(new(10, 0), .1, new HashSet<string>())?.Kind);
    }

    [Fact]
    public void ChordProxyCannotMakeDistinctPartsIdentical()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            // Actual arc height is 0.0004 mm, above matching tolerance (0.00001 mm).
            var a = Quadratic + "10 10 20 0 10 5.0004 20 5.0004 10 0 20 10";
            var b = "0 LINE 8 A 10 10 20 0 11 0 21 10";
            File.WriteAllBytes(Path.Combine(dir.FullName, "a.dxf"), Data(a + " " + Sides));
            File.WriteAllBytes(Path.Combine(dir.FullName, "b.dxf"), Data(b + " " + Sides));
            var rows = Batch.Load([dir.FullName], Cut);
            Assert.All(rows, i => Assert.True(i.Ready));
            Assert.Empty(PartMatcher.Find(rows));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void CliExportsOriginalNativeSplineAfterRepairOnAnotherObject()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "кривая.dxf");
            var output = Path.Combine(dir.FullName, "out");
            File.WriteAllBytes(path, Data(Quarter + " " + Sides + " " + Circle + " " + Circle));
            Assert.Equal(0, Options.Parse([path, "--out", output, "--cut", "A", "--clean", "--export"]).Run(default));
            var copy = Assert.Single(Directory.GetFiles(output, "*.dxf", SearchOption.AllDirectories));
            Assert.Equal(Data(Quarter + " " + Sides + " " + Circle), File.ReadAllBytes(copy));
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.ChangeExtension(copy, ".json")));
            var m = json.RootElement.GetProperty("Export").GetProperty("Reopened").GetProperty("Metrics");
            Assert.Equal(20 + 9 * Math.PI, m.GetProperty("CutLengthMm").GetDouble(), 8);
        }
        finally { dir.Delete(true); }
    }
}
