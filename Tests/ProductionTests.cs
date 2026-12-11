using System.Text;
using System.Text.Json;
using Doctor;
using Xunit;

public class ProductionTests
{
    const string Square = "0 LWPOLYLINE 8 A 90 4 70 1 10 0 20 0 10 10 20 0 10 10 20 10 10 0 20 10";
    const string Hole = "0 CIRCLE 8 A 10 5 20 5 40 2";
    const string Island = "0 CIRCLE 8 A 10 5 20 5 40 1";
    const string Mark = "0 LINE 8 B 10 21 20 10 11 21 21 20";
    static readonly Sheet Steel = new("Сталь", 7850, 3);

    static Review Inspect(string body, int units = 4)
    {
        string text = $"0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 {units} 0 ENDSEC 0 SECTION 2 ENTITIES {body} 0 ENDSEC 0 EOF";
        var doc = Dxf.Parse(Encoding.ASCII.GetBytes(text.Replace(' ', '\n')));
        return new(doc, new(new() { ["A"] = Role.Cut, ["B"] = Role.Engrave }));
    }

    [Fact]
    public void BlankExcludesMarkingAndAccountsForIsland()
    {
        var result = Inspect($"{Square} {Hole} {Island} {Mark}").Current.Check;
        var p = ProductionStats.Calculate(result, 1, Steel);
        Assert.Equal(10, result.Metrics.EngravingLengthMm);
        Assert.Equal(10, p.WidthMm);
        Assert.Equal(10, p.HeightMm);
        Assert.Equal(100, p.BlankAreaMm2);
        Assert.Equal(100 - 3 * Math.PI, p.UtilizationPercent!.Value, 8);
        Assert.Equal(2, p.OutsideContours);
        Assert.Equal(3, p.EstimatedPierces);
        Assert.Equal(1, result.Metrics.Holes);
        Assert.Equal((100 - 3 * Math.PI) * 3 * 7850 / 1e9, p.MassKg!.Value, 10);
    }

    [Fact]
    public void OrientedDrawingPathIsClosedEvenWithReversedEdges()
    {
        var r = Inspect("0 LINE 8 A 10 0 20 0 11 10 21 0 0 LINE 8 A 10 0 20 0 11 0 21 10 0 LINE 8 A 10 10 20 0 11 0 21 10");
        var path = Assert.Single(r.Current.Check.Metrics.Nesting!).Path;
        Assert.Equal(3, path.Length);
        for (int i = 0; i < path.Length; i++)
            Assert.Equal(path[i].B, path[(i + 1) % path.Length].A);
    }

    [Fact]
    public void ReversedArcHasMatchingPathDirection()
    {
        var r = Inspect("0 LINE 8 A 10 5 20 0 11 -5 21 0 0 ARC 8 A 10 0 20 0 40 5 50 0 51 180");
        var contour = Assert.Single(r.Current.Check.Metrics.Nesting!);
        Assert.Equal(12.5 * Math.PI, contour.AreaMm2, 8);
        var arc = contour.Path.Single(e => !e.Line);
        Assert.Equal(-Math.PI, arc.Sweep, 9);
        Assert.Equal(5, arc.Point(.5).Y, 9);
    }

    [Fact]
    public void InchMassAndBlankConvertAreaOnlyOnce()
    {
        var result = Inspect(Square, 1).Current.Check;
        var p = ProductionStats.Calculate(result, 25.4, Steel);
        Assert.Equal(254, p.WidthMm);
        Assert.Equal(64516d, p.BlankAreaMm2);
        Assert.Equal(64516 * 3 * 7850d / 1e9, p.MassKg!.Value, 9);
    }

    [Fact]
    public void IncompleteOrOpenGeometryCannotYieldMass()
    {
        foreach (var r in new[] { Inspect(Square, 0), Inspect($"{Square} 0 INSERT 8 A 2 X"), Inspect(Square.Replace("70 1", "70 0")) })
        {
            var p = ProductionStats.Calculate(r.Current.Check, r.Document.UnitMm, Steel);
            Assert.Null(p.MassKg);
            Assert.Null(p.EstimatedPierces);
            Assert.Null(p.UtilizationPercent);
            Assert.Null(r.Current.Check.Metrics.Nesting);
        }
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(7850, -1)]
    [InlineData(double.NaN, 4)]
    [InlineData(5000, double.PositiveInfinity)]
    public void InvalidInputsDoNotGenerateMass(double density, double thickness)
    {
        var result = Inspect(Square).Current.Check;
        Assert.Null(ProductionStats.Calculate(result, 1, new("Test", density, thickness)).MassKg);
        Assert.Null(ProductionStats.Calculate(result, 1, null).MassKg);
    }

    [Fact]
    public void ExportIncludesStockInputsAndCalculatedMassWithoutChangingDxf()
    {
        var r = Inspect(Square);
        r.Sheet = Steel;
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(temp.FullName, "part.dxf");
            Reports.Export(r, path);
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.ChangeExtension(path, ".json")));
            var stock = json.RootElement.GetProperty("Production");
            Assert.Equal(7850, stock.GetProperty("Sheet").GetProperty("DensityKgM3").GetDouble());
            Assert.Equal(.002355, stock.GetProperty("After").GetProperty("MassKg").GetDouble(), 9);
            Assert.Equal(r.Document.Hash, Dxf.Open(path).Hash);
            Assert.False(json.RootElement.GetProperty("After").GetProperty("Metrics").GetProperty("Nesting")[0].TryGetProperty("Path", out _));
        }
        finally { temp.Delete(true); }
    }
}
