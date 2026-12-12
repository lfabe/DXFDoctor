using Doctor;
using System.Text;
using Xunit;

public class MarkingTests
{
    const string Plate = "0 LWPOLYLINE 5 23 8 0 90 4 70 1 10 0 20 0 10 500 20 0 10 500 20 100 10 0 20 100";
    static Profile Profile => new(new() { ["0"] = Role.Cut, ["M"] = Role.Engrave });
    static byte[] Drawing(string body, int units = 4, string tables = "", string version = "AC1027") =>
        Encoding.ASCII.GetBytes($"0 SECTION 2 HEADER 9 $ACADVER 1 {version} 9 $INSUNITS 70 {units} 9 $HANDSEED 5 30 0 ENDSEC {tables}0 SECTION 2 ENTITIES {body} 0 ENDSEC 0 EOF".Replace(' ', '\n'));
    static Review Open(string body) => new(Dxf.Parse(Drawing(body)), Profile);

    [Theory]
    [InlineData("АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯ")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ")]
    [InlineData("0123456789 № /-+_.,:()")]
    public void AlphabetRoundTripsWithoutOverlapsOrAutomaticClosure(string text)
    {
        var r = Open(Plate);
        var plan = new Marking(text).Prepare(r);
        Assert.Equal(text, plan.Changes.Single().Mark!.Text);
        Assert.Empty(plan.After.Check.Issues);
        Assert.Equal(0, plan.After.Check.Metrics.Holes);
        Assert.Equal(plan.Before.Check.Metrics.CutLengthMm, plan.After.Check.Metrics.CutLengthMm);
        Assert.Equal(plan.Before.Check.Metrics.CutAreaMm2, plan.After.Check.Metrics.CutAreaMm2);
        var data = Dxf.Write(r.Document, plan.After.State);
        var d = Dxf.Parse(data);
        Assert.All(d.Original.Skip(1), e => { Assert.Equal("LINE", e.Type); Assert.Equal("DD_MARK", e.Layer); });
        Assert.Equal(plan.After.Check.Metrics.EngravingLengthMm, new Review(d, Profile).Current.Check.Metrics.EngravingLengthMm);
    }

    [Theory]
    [InlineData("0 CIRCLE 8 0 10 250 20 50 40 1")]
    [InlineData("0 CIRCLE 8 0 10 250 20 50 40 40")]
    [InlineData("0 LINE 8 M 10 247 20 50 11 252 21 50")]
    [InlineData("0 LINE 8 M 10 200 20 53 11 450 21 53")]
    public void PlacementExcludesCutoutsAndExistingEngraving(string extra)
    {
        var r = Open(Plate + " " + extra);
        var options = new Marking("A-01", CenterMm: new(250,50));
        Assert.Throws<InvalidOperationException>(() => options.Prepare(r));
        var plan = (options with { CenterMm = null }).Prepare(r);
        Assert.NotEqual(new P(250,50), plan.Changes.Single().Mark!.Center);
    }

    [Fact]
    public void NarrowPartRotatesWithoutShrinking()
    {
        var r = Open("0 LWPOLYLINE 8 0 90 4 70 1 10 0 20 0 10 10 20 0 10 10 20 80 10 0 20 80");
        var option = new Marking("Стойка-42");
        Assert.True(option.Prepare(r).Changes.Single().Mark!.Vertical);
        Assert.Throws<InvalidOperationException>(() => (option with { Direction = MarkDirection.Horizontal }).Prepare(r));
        Assert.Throws<InvalidOperationException>(() => (option with { MarginMm = 5 }).Prepare(r));
        Assert.Throws<InvalidOperationException>(() => (option with { CenterMm = new(-30,40) }).Prepare(r));
    }

    [Fact]
    public void NewLayerHandlesAndUnitConversion()
    {
        var table = "0 SECTION 2 TABLES 0 TABLE 2 LAYER 5 2 70 1 0 LAYER 5 60 2 0 70 0 62 7 6 CONTINUOUS 0 ENDTAB 0 ENDSEC ";
        var r = new Review(Dxf.Parse(Drawing(Plate, 1, table)),Profile);
        var plan = new Marking("Т", 5, CenterMm: new(254,254)).Prepare(r);
        var result = Dxf.Parse(Dxf.Write(r.Document, plan.After.State));
        Assert.Contains("70\n2\n0\nLAYER",result.Source);
        Assert.Contains("AcDbLayerTableRecord\n2\nDD_MARK",result.Source);
        Assert.Contains("$HANDSEED\n5\n64",result.Source);
        Assert.Equal("62",result.Original[1].Handle);
        Assert.Equal(5, result.Original[2].Edges.Single().Length * 25.4, 8);
        Assert.Equal(new P(10,10), plan.Changes[0].To!.Value);
        Assert.Equal(4, new Review(result,Profile).Current.Check.Metrics.FreeEnds);
    }

    [Fact]
    public void MarkChargesEngravingAndSurvivesUndo()
    {
        var r = Open(Plate);
        r.Pricing = new(Tariff.Example);
        var original = r.Estimate()!.Amount!;
        var plan = new Marking("ОПОРА").Prepare(r);
        r.Apply(plan);
        Assert.True(r.Estimate()!.Amount!.Total > original.Total);
        Assert.Throws<InvalidOperationException>(() => new Marking("X").Prepare(r));
        r.Undo();
        Assert.Equal(original, r.Estimate()!.Amount);
        Assert.Equal(Drawing(Plate),Dxf.Write(r.Document,r.Current.State));
        r.Redo();
        Assert.Same(plan.After, r.Current);
    }

    [Fact]
    public void InvalidInputsAndBrokenContoursRejected()
    {
        var r = Open(Plate);
        Assert.Throws<ArgumentException>(() => new Marking("Я?").Prepare(r));
        Assert.Throws<ArgumentException>(() => new Marking(" ", 1).Prepare(r));
        Assert.Throws<ArgumentException>(() => new Marking("A", double.NaN).Prepare(r));
        Assert.Throws<ArgumentException>(() => new Marking("A", MarginMm:-1).Prepare(r));
        Assert.Throws<InvalidOperationException>(() => new Marking("A").Prepare(Open("0 LINE 8 0 10 1 20 1 11 12 21 1")));
        Assert.Throws<OperationCanceledException>(() => new Marking("A").Prepare(r,ct:new(true)));
    }

    [Fact]
    public void BatchUsesStableNumbersDespiteSkippedFiles()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllBytes(Path.Combine(dir.FullName,"1.dxf"),Drawing(Plate));
            File.WriteAllBytes(Path.Combine(dir.FullName,"2.dxf"),Drawing("0 CIRCLE 8 0 10 0 20 0 40 1"));
            File.WriteAllBytes(Path.Combine(dir.FullName,"3.dxf"),Drawing(Plate));
            var rows = Batch.Load([dir.FullName],new(new()));
            var options = new Marking("{n}-{file}",Start:99);
            Assert.All(Batch.PreviewMarks(rows,options),p=>Assert.Null(p.Plan));
            foreach (var item in rows) item.ConfirmCut();
            var plans = Batch.PreviewMarks(rows,options);
            Assert.Null(plans[1].Plan);
            Assert.Equal("099-1",plans[0].Plan!.Changes[0].Mark!.Text);
            Assert.Equal("101-3",plans[2].Plan!.Changes[0].Mark!.Text);
            Batch.Apply(plans);
            Assert.False(rows[1].Changed);
            Assert.Throws<InvalidOperationException>(() => Batch.Apply(plans));
            Assert.Equal(2,Batch.Export(rows.Where(i => i.Changed),Path.Combine(dir.FullName,"out")));
        }
        finally { dir.Delete(true); }
    }
}
