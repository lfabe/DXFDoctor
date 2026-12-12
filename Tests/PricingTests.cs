using Doctor;
using System.Text;
using System.Text.Json;
using System.IO.Compression;
using System.Xml.Linq;
using Xunit;

public class PricingTests
{
    const string Plate = "0 LWPOLYLINE 8 A 90 4 70 1 10 0 20 0 10 1000 20 0 10 1000 20 500 10 0 20 500";
    const string Mark = "0 LINE 8 M 10 100 20 100 11 200 21 100";
    const string Hole = "0 CIRCLE 8 A 10 500 20 250 40 100";
    static Profile Profile => new(new() { ["A"] = Role.Cut, ["M"] = Role.Engrave });
    static byte[] Drawing(string body, int units = 4) =>
        Encoding.ASCII.GetBytes($"0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 {units} 0 ENDSEC 0 SECTION 2 ENTITIES {body} 0 ENDSEC 0 EOF".Replace(' ', '\n'));
    static Review Open(string body, int units = 4) => new(Dxf.Parse(Drawing(body,units)),Profile);

    [Fact]
    public void MetrePricesChargeSetupOnceThenMarkupThenMinimum()
    {
        var r = Open($"{Plate} {Mark}");
        Assert.Null(r.Estimate());
        r.Pricing = new(Tariff.Example with { MarkupPercent = 10, Minimum = 500 }, 2);
        var c = r.Estimate()!.Amount!;
        Assert.Equal(300m,c.Cutting);
        Assert.Equal(5m,c.Engraving);
        Assert.Equal(4m,c.Piercing);
        Assert.Equal(100m,c.Setup);
        Assert.Equal(40.9m,c.Markup);
        Assert.Equal(50.1m,c.MinimumExtra);
        Assert.Equal(500m,c.Total);
        Assert.Equal(250m,c.UnitPrice);
        Assert.Null(c.MachineMinutes);
    }

    [Fact]
    public void HourlyModeDoesNotChargeMetrePricesTwice()
    {
        var r = Open($"{Plate} {Mark}");
        r.Pricing = new(Tariff.Example with { Mode = PricingMode.MachineTime },2);
        var c = r.Estimate()!.Amount!;
        Assert.Equal(120m,c.Cutting);
        Assert.Equal(2m,c.Engraving);
        Assert.Equal(1.6m,c.Piercing);
        Assert.Equal(2.06m,c.MachineMinutes!.Value,10);
        Assert.Equal(223.60m,c.Total);
    }

    [Fact]
    public void MaterialCostUsesChosenAreaAndActualThickness()
    {
        var r = Open($"{Plate} {Hole}");
        r.Pricing = new(Tariff.Example with { Material = MaterialBasis.Part },2);
        Assert.Null(r.Estimate()!.Amount);
        r.Sheet = new("Сталь",7850,3);
        var net = r.Estimate()!.Amount!;
        Assert.Equal(2*(500000-10000*Math.PI)*7850*3/1e9,(double)net.ChargedKg!.Value,9);
        Assert.Equal(8m,net.Piercing);
        r.Pricing = new(Tariff.Example with { Material = MaterialBasis.Blank },2);
        var blank = r.Estimate()!.Amount!;
        Assert.Equal(23.55m,blank.ChargedKg);
        Assert.Equal(2119.50m,blank.Material);
        Assert.True(blank.Material>net.Material);
        r.Sheet = r.Sheet with { ThicknessMm = 6 };
        Assert.Equal(4239m,r.Estimate()!.Amount!.Material);
    }

    [Fact]
    public void RoundingIsPerComponentPerRun()
    {
        var r = Open(Plate);
        r.Pricing = new(new("Тест",CutPerMetre:.005m,PerPierce:.005m),3);
        var c = r.Estimate()!.Amount!;
        Assert.Equal(.05m,c.Cutting);
        Assert.Equal(.02m,c.Piercing);
        Assert.Equal(.07m,c.Total);
        Assert.Equal(.02m,c.UnitPrice);
    }

    [Fact]
    public void PhysicalLengthsAreConvertedOnce()
    {
        var r = Open(Plate,1);
        r.Pricing = new(new("Тест",CutPerMetre:10));
        Assert.Equal(762m,r.Estimate()!.Amount!.Cutting);
    }

    [Fact]
    public void IncompleteGeometryAndMissingSpeedAreExplicit()
    {
        var p = new Pricing(Tariff.Example with { Mode = PricingMode.MachineTime,EngraveMmPerMinute = 0 });
        foreach(var r in new[]{Open(Plate,0),Open($"{Plate} {Mark}"),Open(Plate.Replace("70 1","70 0"))})
        {
            r.Pricing=p;
            Assert.Null(r.Estimate()!.Amount);
            Assert.NotEmpty(r.Estimate()!.Reason!);
        }
        var plate = Open(Plate);
        plate.Pricing = p;
        Assert.Null(plate.Estimate(pending:true)!.Amount);
        Assert.NotNull(plate.Estimate()!.Amount);
    }

    [Fact]
    public void InvalidRatesAreRejected()
    {
        var t = Tariff.Example;
        foreach(var invalid in new[] { t with { PerPierce = -1 },t with { CutPerMetre = 0 },
            t with { Mode = PricingMode.MachineTime, CutMmPerMinute = 0 },t with { MarkupPercent = 10001 },
            t with { Material = MaterialBasis.Part, PerKg = 0 }, t with { Mode = (PricingMode)72 } })
            Assert.Throws<ArgumentException>(invalid.Validate);
        Assert.Throws<ArgumentException>(() => new Pricing(t,0).Validate());
    }

    [Fact]
    public void RepairsUndoAndDfmRepriceWithoutStaleNumbers()
    {
        var r = Open($"{Plate} {Hole} {Hole}");
        r.Pricing = new(Tariff.Example with { Material = MaterialBasis.Blank });
        Assert.Null(r.Estimate()!.Amount);
        var repair = r.Prepare(null);
        r.Apply(repair);
        Assert.Null(r.Estimate()!.Amount);
        r = r.WithDfm(DfmProfile.Example);
        var total = r.Estimate()!.Amount!.Total;
        r.Undo();
        Assert.Null(r.Estimate()!.Amount);
        r.Redo();
        Assert.Equal(total,r.Estimate()!.Amount!.Total);
    }

    [Fact]
    public void ReportsReconcilePartialBatchAndPreserveSource()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName,"valid.dxf");
            var other = Path.Combine(dir.FullName,"other.dxf");
            var bytes = Drawing(Plate);
            File.WriteAllBytes(path,bytes);
            File.WriteAllBytes(other,bytes);
            var rows = Batch.Load([path,other],Profile);
            rows[0].SetPricing(new(Tariff.Example,2));
            var estimate = EstimateTotals.Of(rows.Select(row=>row.Estimate));
            Assert.Equal(1,estimate.Priced);
            Assert.Equal(404m,estimate.Total);
            var result = Path.Combine(dir.FullName,"checked.dxf");
            Reports.Export(rows[0].Review!,result);
            Assert.Equal(bytes,File.ReadAllBytes(result));
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.ChangeExtension(result,".json")));
            var price = json.RootElement.GetProperty("Estimate");
            Assert.Equal(2,price.GetProperty("Quantity").GetInt32());
            Assert.Equal(404m,price.GetProperty("After").GetProperty("Amount").GetProperty("Total").GetDecimal());
            var xlsx = Path.Combine(dir.FullName,"quote.xlsx");
            BatchWorkbook.Save(xlsx,rows);
            using var zip = ZipFile.OpenRead(xlsx);
            using var stream = zip.GetEntry("xl/worksheets/sheet3.xml")!.Open();
            var xml = XDocument.Load(stream);
            var ns = xml.Root!.Name.Namespace;
            var cells=xml.Descendants(ns+"c").ToDictionary(c=>(string)c.Attribute("r")!);
            Assert.Equal("Тариф не задан",cells["AA3"].Value);
            Assert.False(cells.ContainsKey("F3"));
            Assert.Equal(404m,decimal.Parse(cells["F2"].Value,System.Globalization.CultureInfo.InvariantCulture));
        }
        finally { dir.Delete(true); }
    }
}
