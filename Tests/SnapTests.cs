using Doctor;
using Xunit;

public class SnapTests
{
    static readonly Edge Horizontal = new(new(0, 0), new(100, 0));
    static readonly Edge Circle = new(new(10, 0), new(10, 0), default, 10, Math.Tau);
    static Entity Layer(string name, params Edge[] edges) => new(1, "TEST", name, "", edges, 0, 0, "", false);
    static MeasureSnap Index(params Edge[] edges) => new([Layer("A", edges)]);
    static readonly HashSet<string> Visible = [];

    static void At(SnapPoint? actual, SnapKind kind, P expected)
    {
        Assert.True(actual.HasValue);
        Assert.Equal(kind, actual.Value.Kind);
        Assert.True((actual.Value.Point - expected).Len() < 1e-9);
    }

    [Theory]
    [InlineData(0.6, 0.1, SnapKind.Endpoint, 0)]
    [InlineData(99.7, 0.2, SnapKind.Endpoint, 100)]
    [InlineData(49.2, 0.1, SnapKind.Midpoint, 50)]
    [InlineData(18.7, 0.6, SnapKind.Nearest, 18.7)]
    public void LineFeaturesTakePriority(double x, double y, SnapKind kind, double target)
        => At(Index(Horizontal).Find(new(x, y), 1, Visible), kind, new(target, 0));

    [Fact]
    public void CornerUsesExactVertex()
    {
        var index = Index(Horizontal, new Edge(new(0, 0), new(0, 100)));
        At(index.Find(new(.1, .3), 1, Visible), SnapKind.Endpoint, default);
        Assert.Null(index.Find(new(-1.1, 0), 1, Visible));
    }

    [Fact]
    public void CentreQuadrantsAndRadialProjection()
    {
        var index = Index(Circle);
        At(index.Find(new(.1, .1), 1, Visible), SnapKind.Center, default);
        At(index.Find(new(.2, 10.1), 1, Visible), SnapKind.Quadrant, new(0, 10));
        At(index.Find(new(6.3, 8.4), 1, Visible), SnapKind.Nearest, new(6, 8));
    }

    [Theory]
    [InlineData(1, -1)]
    [InlineData(-1, 1)]
    public void SignedBulgeMidpoint(double bulge, double sign)
    {
        var index = Index(Edge.Bulge(new(-10, 0), new(10, 0), bulge));
        At(index.Find(new(.25, 10 * sign), 1, Visible), SnapKind.Midpoint, new(0, 10 * sign));
        Assert.Null(index.Find(new(0, -10 * sign), 1, Visible));
        var cursor = new P(6.1, 8 * sign);
        At(index.Find(cursor, 1, Visible), SnapKind.Nearest, cursor * (10 / Math.Sqrt(6.1 * 6.1 + 64)));
    }

    [Fact]
    public void ArcCentreOutsideSweptBounds()
    {
        var arc = Edge.Bulge(new(-10, 0), new(10, 0), .25);
        At(Index(arc).Find(arc.C, 1, Visible), SnapKind.Center, arc.C);
    }

    [Fact]
    public void CrossingsAndTangent()
    {
        var vertical = new Edge(new(6, -30), new(6, 30));
        At(Index(Horizontal, vertical).Find(new(6.2, .1), 1, Visible), SnapKind.Intersection, new(6, 0));
        At(Index(Circle, vertical).Find(new(6.2, 8.2), 1, Visible), SnapKind.Intersection, new(6, 8));
        var tangent = new Edge(new(-10, 10), new(30, 10));
        At(Index(Circle, tangent).Find(new(.1, 10), 1, Visible), SnapKind.Intersection, new(0, 10));
    }

    [Fact]
    public void PerpendicularOnlyOnFiniteLine()
    {
        var index = Index(Horizontal);
        At(index.Find(new(19.6, .2), 1, Visible, new(20, 12)), SnapKind.Perpendicular, new(20, 0));
        Assert.Null(index.Find(new(105, .1), 1, Visible, new(105, 12)));
    }

    [Fact]
    public void HiddenLayerDoesNotContributeIntersectionsOrCentres()
    {
        var index = new MeasureSnap([Layer("A", Horizontal), Layer("B", Circle)]);
        At(index.Find(new(10.2, 0), 1, new HashSet<string> { "B" }), SnapKind.Nearest, new(10.2, 0));
        Assert.Null(index.Find(default, 1, new HashSet<string> { "A", "B" }));
    }

    [Fact]
    public void RadiusIsInclusiveAndEmptySpaceIsFree()
    {
        var index = Index(Horizontal);
        At(index.Find(new(50, 1), 1, Visible), SnapKind.Midpoint, new(50, 0));
        Assert.Null(index.Find(new(50, 1.01), 1, Visible));
        Assert.Null(Index().Find(default, 1, Visible));
        At(Index(new Edge(default, default)).Find(default, 1, Visible), SnapKind.Endpoint, default);
    }
}
