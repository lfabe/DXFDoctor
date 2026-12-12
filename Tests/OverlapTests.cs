using Doctor;
using System.Text;
using Xunit;

public class OverlapTests
{
    const string Return = "0 LINE 8 A 10 0 20 0 11 10 21 0 " +
        "0 LINE 8 A 10 10 20 0 11 10.0000000000001 21 -0.5 " +
        "0 LINE 8 A 10 10 20 6 11 10.0000000000001 21 -0.5 " +
        "0 LINE 8 A 10 10 20 6 11 0 21 6 0 LINE 8 A 10 0 20 6 11 0 21 0";

    [Theory]
    [InlineData("10.0000000000001")]
    [InlineData("9.9999999999999")]
    [InlineData("10")]
    public void ReturnPreviewTrimsOnlyTheTipAndRoundTrips(string x)
    {
        var review = Check(Return.Replace("10.0000000000001", x));
        var before = review.Current;
        var issue = Assert.Single(before.Check.Issues, i => i.Fix == ActionKind.TrimReturn);
        Assert.Throws<InvalidOperationException>(() => review.Prepare(null));
        var plan = review.Prepare(issue);
        Assert.Same(before, review.Current);
        var change = Assert.Single(plan.Changes);
        Assert.Equal(2, change.Removed);
        Assert.Equal(new P(10, 0), change.To);
        Assert.Equal(.5, change.DeviationMm, 9);
        review.Apply(plan);
        Assert.Equal(Status.Passed, review.Current.Check.Status);
        Assert.Equal(32, review.Current.Check.Metrics.CutLengthMm);
        Assert.Equal(60, review.Current.Check.Metrics.CutAreaMm2);
        var saved = Dxf.Parse(Dxf.Write(review.Document, review.Current.State));
        Assert.Equal(Status.Passed, new Review(saved, review.Profile).Current.Check.Status);
        review.Undo();
        Assert.Same(before, review.Current);
        review.Redo();
        Assert.Same(plan.After, review.Current);
    }

    [Fact]
    public void SeparateReturnBatchRepairsBothAndCanBeUndone()
    {
        var review = Check(Return.Replace("0 LINE 8 A 10 10 20 6 11 0 21 6",
            "0 LINE 8 A 10 10 20 6 11 -0.5 21 6 0 LINE 8 A 10 -0.5 20 6 11 0 21 6"));
        var one = review.Prepare(review.Current.Check.Issues.First(i => i.Fix == ActionKind.TrimReturn));
        Assert.Equal(Status.Failed, one.After.Check.Status);
        var both = review.PrepareReturns();
        Assert.Equal(2, both.Changes.Length);
        review.Apply(both);
        Assert.Equal(Status.Passed, review.Current.Check.Status);
        Assert.Equal(32, review.Current.Check.Metrics.CutLengthMm);
        review.Undo();
        Assert.Same(review.Initial, review.Current);
    }

    [Fact]
    public void ReturnsRespectUnitsAttributesLimitAndTopology()
    {
        var r = Check(Return);
        foreach (var blocked in new[] {
            new Review(r.Document, r.Profile with { ReturnLimit = .49 }),
            new Review(r.Document, r.Profile with { Clean = false }),
            Check(Return, 1),
            Check(Return.Replace("10 10 20 0 11", "62 2 10 10 20 0 11")),
            Check(Return + " 0 LINE 8 A 10 10 20 0 11 12 21 3"),
            Check(Return + " 0 CIRCLE 8 A 10 10 20 -0.25 40 0.1"),
            Check(Return.Replace("10 0 20 6 11 0 21 0", "10 0 20 6 11 0 21 1"))
        })
        {
            Assert.DoesNotContain(blocked.Current.Check.Issues, i => i.Fix == ActionKind.TrimReturn);
            Assert.Throws<InvalidOperationException>(() => blocked.PrepareReturns());
        }
    }

    static Review Check(string body, int units = 4)
    {
        var text = $"0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 {units} 0 ENDSEC 0 SECTION 2 ENTITIES {body} 0 ENDSEC 0 EOF";
        var doc = Dxf.Parse(Encoding.ASCII.GetBytes(text.Replace(' ', '\n')));
        return new Review(doc, new Profile(new() { ["A"] = Role.Cut }, Near: 0));
    }

    [Theory]
    [InlineData("9.9999999999999")]
    [InlineData("10.0000000000001")]
    public void BacktrackingContourFailsOnEitherSideOfRoundingBoundary(string x)
    {
        var review = Check($"0 LWPOLYLINE 8 A 90 5 70 1 10 0 20 0 10 {x} 20 0 10 10 20 -0.5 10 10 20 6 10 0 20 6");
        var result = review.Current.Check;
        Assert.Equal(Status.Failed, result.Status);
        Assert.Null(result.Metrics.CutAreaMm2);
        var issue = Assert.Single(result.Issues, i => i.Code == "GEO-002");
        Assert.Equal(.5, issue.ValueMm!.Value, 9);
        Assert.Equal(-.25, issue.At!.Value.Y, 9);
        Assert.Equal(ActionKind.None, issue.Fix);
        Assert.Contains(result.Issues, i => i.Code == "GEO-010");
    }

    [Fact]
    public void ExactPartialOverlapRetainsMergeAndSharedEndpoints()
    {
        var review = Check("0 LINE 8 A 10 0 20 0 11 10 21 0 0 LINE 8 A 10 12 20 0 11 8 21 0");
        var issue = Assert.Single(review.Current.Check.Issues, i => i.Code == "GEO-002");
        Assert.Equal(ActionKind.Merge, issue.Fix);
        Assert.Equal(new SpanMeasurement(new(8, 0), new(10, 0)), issue.OverlapSpan);
        Assert.Equal(new P(9, 0), issue.At);
        Assert.NotNull(new Edge(new(0, 0), new(1, 0)).OverlapSpan(new(new(1 - 1e-10, 0), new(2, 0))));
    }

    [Fact]
    public void ObliqueReturnIsIndependentOfDirectionAndPairOrder()
    {
        Edge axis = new(new(0, 0), new(30, 40));
        Edge back = new(new(30, 40), new(29.7 + 1e-12, 39.6));
        foreach (var span in new[] { axis.OverlapSpan(back), back.OverlapSpan(axis), new Edge(axis.B, axis.A).OverlapSpan(back) })
        {
            Assert.NotNull(span);
            Assert.Equal(.5, span.Value.Length, 9);
        }
        Assert.False(axis.CanMerge(back));
    }

    [Fact]
    public void ApproximateMatchIsNotAnEdit()
    {
        var review = Check("0 LINE 8 A 10 0 20 0 11 10 21 0 0 LINE 8 A 10 12 20 0.000000001 11 8 21 0", 1);
        var issue = Assert.Single(review.Current.Check.Issues, i => i.Code == "GEO-002");
        Assert.Equal(50.8, issue.ValueMm!.Value, 9);
        Assert.Equal(ActionKind.None, issue.Fix);
        Assert.Throws<InvalidOperationException>(() => review.Prepare(null));
        Assert.False(review.CanUndo);
    }

    [Theory]
    [InlineData("10 10 20 0 11 15 21 0")]
    [InlineData("10 8 20 0.00000002 11 15 21 0.00000002")]
    [InlineData("10 5 20 -1 11 5 21 1")]
    [InlineData("10 5 20 0 11 5 21 1")]
    public void NoOverlapAtOrdinaryJoinsOrOutsideNumericalTolerance(string coordinates)
    {
        var review = Check("0 LINE 8 A 10 0 20 0 11 10 21 0 0 LINE 8 A " + coordinates);
        Assert.DoesNotContain(review.Current.Check.Issues, i => i.Code == "GEO-002");
    }
}
