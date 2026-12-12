using System.Text;
using Doctor;
using Xunit;

public class DfmTests
{
    const string Plate = "0 LWPOLYLINE 8 A 90 4 70 1 10 0 20 0 10 40 20 0 10 40 20 20 10 0 20 20";
    const string Hole = "0 CIRCLE 8 A 10 3 20 10 40 2";
    const string Other = "0 CIRCLE 8 A 10 9 20 10 40 2";
    static Review Check(string body, DfmProfile? rules = null, int units = 4)
    {
        string text = $"0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 {units} 0 ENDSEC 0 SECTION 2 ENTITIES {body} 0 ENDSEC 0 EOF";
        var doc = Dxf.Parse(Encoding.ASCII.GetBytes(text.Replace(' ', '\n')));
        return new(doc, new(new() { ["A"] = Role.Cut, ["B"] = Role.Engrave }) { Dfm = rules });
    }

    [Fact]
    public void LimitsAreOptInAndInclusive()
    {
        var r = Check($"{Plate} {Hole} {Other}");
        Assert.Empty(r.Current.Check.Issues);
        var exact = new DfmProfile("Тест", Hole: 4, Web: 2, EdgeClearance: 1, Angle: 90, MaxWidth: 40, MaxHeight: 20);
        Assert.Empty(r.WithDfm(exact).Current.Check.Issues);
        var result = r.WithDfm(exact with { Hole = 5, Web = 3, EdgeClearance = 2 }).Current.Check;
        Assert.Equal(Status.Warnings, result.Status);
        Assert.Equal(["DFM-001","DFM-001","DFM-003","DFM-004"], result.Issues.Select(x => x.Code));
        Assert.Equal([4d,4,2,1], result.Issues.Select(x => x.ValueMm!.Value));
        Assert.All(result.Issues, i =>
        {
            Assert.Equal(ActionKind.None, i.Fix);
            Assert.Equal(i.ValueMm!.Value, (i.At!.Value - i.Target!.Value).Len(), 8);
        });
        Assert.Same(r.Current.Check.Metrics, result.Metrics);
    }

    [Theory]
    [InlineData("10 6 20 7 10 30 20 7 10 30 20 9 10 6 20 9")]
    [InlineData("10 6 20 9 10 30 20 9 10 30 20 7 10 6 20 7")]
    public void OpposingFacesDetectSlotInEitherWinding(string vertices)
    {
        string slot = "0 LWPOLYLINE 8 A 90 4 70 1 " + vertices;
        var profile = new DfmProfile("Паз", Slot: 3, Web: 3, Kerf: 2.5);
        var result = Check($"{Plate} {slot}", profile).Current.Check;
        Assert.Equal(["DFM-002","DFM-008"], result.Issues.Select(i => i.Code));
        Assert.All(result.Issues, i => Assert.Equal(2, i.ValueMm));
        Assert.Equal("DFM-003", Assert.Single(Check(slot, profile).Current.Check.Issues).Code);
    }

    [Fact]
    public void ArcHoleIsRoundAndIslandIsNotAHole()
    {
        var arcs = "0 ARC 8 A 10 20 20 10 40 4 50 0 51 180 0 ARC 8 A 10 20 20 10 40 4 50 180 51 360";
        var island = "0 CIRCLE 8 A 10 20 20 10 40 3";
        var r = Check($"{Plate} {arcs} {island}", new("Дуги", Hole: 10, Web: 5, EdgeClearance: 3, InsideRadius: 5));
        var warning = Assert.Single(r.Current.Check.Issues);
        Assert.Equal("DFM-001", warning.Code);
        Assert.Equal(8, warning.ValueMm);
        Assert.Equal(2, warning.Ids!.Length);
    }

    [Fact]
    public void InsideFilletsAndKerfUseConcaveSide()
    {
        var slot = "0 LWPOLYLINE 8 A 90 4 70 1 10 6 20 7 10 30 20 7 42 1 10 30 20 9 10 6 20 9 42 1";
        var profile = new DfmProfile("Радиус", InsideRadius: 2, Kerf: 2.2, Angle: 160);
        Assert.Empty(Check(slot, profile).Current.Check.Issues);
        var r = Check($"{Plate} {slot}", profile with { Angle = 45 });
        Assert.Equal(2, r.Current.Check.Issues.Count(i => i.Code == "DFM-007" && Math.Abs(i.ValueMm!.Value - 1) < 1e-8));
        Assert.Equal(3, r.Current.Check.Issues.Count(i => i.Code == "DFM-008"));
    }

    [Fact]
    public void WebDoesNotSpanAnInterveningHole()
    {
        var r = Check($"{Plate} {Hole} {Other} 0 CIRCLE 8 A 10 15 20 10 40 2", new("Перемычки", Web: 10));
        Assert.Equal(2, r.Current.Check.Issues.Length);
        Assert.All(r.Current.Check.Issues, i =>
        {
            Assert.Equal("DFM-003", i.Code);
            Assert.Equal(2, i.ValueMm);
        });
    }

    [Fact]
    public void SharpAnglesUseDegrees()
    {
        var r = Check("0 LWPOLYLINE 8 A 90 3 70 1 10 0 20 0 10 10 20 0 10 0 20 10", new("Угол", Angle: 46));
        Assert.Equal(2, r.Current.Check.Issues.Length);
        Assert.All(r.Current.Check.Issues, i =>
        {
            Assert.Equal("DFM-005", i.Code);
            Assert.Equal(45, i.AngleDegrees!.Value, 8);
            Assert.Null(i.ValueMm);
            Assert.Contains("°", i.Measurement);
        });
    }

    [Fact]
    public void StockFitsRotatedAndUsesMillimetersWithoutMarking()
    {
        var rules = new DfmProfile("Поле", MaxWidth: 510, MaxHeight: 1020);
        var r = Check($"{Plate} 0 LINE 8 B 10 0 20 100 11 4 21 100", rules, 1);
        Assert.Empty(r.Current.Check.Issues);
        var issue = Assert.Single(r.WithDfm(rules with { Rotate = false }).Current.Check.Issues);
        Assert.Equal("DFM-006", issue.Code);
        Assert.Equal(1016, issue.ValueMm);
        Assert.Equal(510, issue.LimitMm);
        Assert.Single(r.WithDfm(rules with { MaxHeight = 0 }).Current.Check.Issues);
    }

    [Fact]
    public void UnknownUnitsAndOpenCutsCannotPassDfm()
    {
        foreach (var r in new[] { Check(Plate, DfmProfile.Example, 0),
            Check("0 LINE 8 A 10 0 20 0 11 5 21 0", DfmProfile.Example) })
        {
            Assert.Equal("Неполная", r.Current.Check.DfmStatus);
            Assert.Equal("DFM-000", Assert.Single(r.Current.Check.Issues, i => i.IsDfm).Code);
        }
    }

    [Fact]
    public void ProfileChangesRecheckBothHistoryStacksWithoutEditingGeometry()
    {
        var r = Check($"{Plate} {Hole} {Hole}", DfmProfile.Example);
        r.Apply(r.Prepare(null));
        Assert.Equal(["DFM-001","DFM-004"], r.Current.Check.Issues.Select(i => i.Code));
        var state = r.Current.State;
        r = r.WithDfm(null);
        Assert.Empty(r.Current.Check.Issues);
        r.Undo();
        Assert.True(r.Current.Check.Blocking);
        r = r.WithDfm(DfmProfile.Example);
        Assert.Contains(r.Current.Check.Issues, i => i.Code == "DFM-000");
        r.Redo();
        Assert.Same(state, r.Current.State);
        Assert.Equal(["DFM-001","DFM-004"], r.Current.Check.Issues.Select(i => i.Code));
        Assert.Equal(DfmProfile.Example.Stock, r.Sheet);
        Assert.Throws<OperationCanceledException>(() => r.WithDfm(null, new CancellationToken(true)));
    }

    [Fact]
    public void ProfilesValidateAndRoundTrip()
    {
        using var dir = new TempProfileDirectory();
        var library = new DfmLibrary(Path.Combine(dir.Path, "test.json"));
        var example = DfmProfile.Example;
        library.Save(example);
        Assert.Equal(example, Assert.Single(library.Load()));
        var updated = example with { Name = example.Name.ToUpperInvariant(), Slot = 12 };
        library.Save(updated);
        Assert.Equal(updated, Assert.Single(library.Load()));
        Assert.Throws<ArgumentException>(() => library.Save(new("Пустой")));
        Assert.Throws<ArgumentException>(() => library.Save(example with { Hole = double.NaN }));
        Assert.Throws<ArgumentException>(() => library.Save(example with { Angle = 190 }));
        Assert.Throws<ArgumentException>(() => library.Save(example with { Stock = new("Медь", 100, 0) }));
        library.Delete(example.Name);
        Assert.Empty(library.Load());
    }

    sealed class TempProfileDirectory : IDisposable
    {
        readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
        public string Path => folder.FullName;
        public void Dispose() => folder.Delete(true);
    }
}
