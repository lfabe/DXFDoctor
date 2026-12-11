using Doctor;
using Xunit;

public class MeasurementTests
{
    static readonly Edge Base = new(new(0, 0), new(10, 0));
    static Edge Circle(double x, double y, double r) => new(new(x + r, y), new(x + r, y), new(x, y), r, Math.Tau);

    [Theory]
    [InlineData(4, 4, 45)]
    [InlineData(-4, 4, 45)]
    [InlineData(0, -3, 90)]
    [InlineData(-3, 0, 0)]
    public void SmallerAngle(double x, double y, double angle)
        => Assert.Equal(angle, Measurements.AngleDegrees(Base, new(default, new(x, y))), 8);

    static void Gap(Edge a, Edge b, double expected)
    {
        foreach (var (x,y) in new[]{(a,b),(b,a)})
        {
            var gap = Measurements.Gap(x,y);
            Assert.Equal(expected, gap.Length, 8);
            Assert.Equal(0, x.Distance(gap.From), 8);
            Assert.Equal(0, y.Distance(gap.To), 8);
        }
    }

    [Fact]
    public void FiniteSegments()
    {
        Gap(Base, new(new(3, 4), new(7, 4)), 4);
        Gap(Base, new(new(13, 4), new(20, 4)), 5);
        Gap(Base, new(new(3, 0), new(15, 0)), 0);
        Gap(Base, new(new(3, -2), new(3, 1)), 0);
    }

    [Fact]
    public void CircularAndConcentricEdges()
    {
        Gap(Circle(0, 0, 4), Circle(0, 0, 1), 3);
        Gap(Circle(0, 0, 1), Circle(3, 4, 1), 3);
        Gap(Circle(0, 0, 10), Circle(3, 4, 1), 4);
        Gap(Circle(0, 0, 2), Circle(2, 0, 2), 0);
        Gap(Base, Circle(5, 3, 3), 0);
        Gap(Base, Circle(6, 6, 2), 4);
    }

    [Fact]
    public void ArcLimitsMatter()
    {
        var lower = Edge.Bulge(new(2, 5), new(8, 5), 1);
        var upper = Edge.Bulge(new(2, 5), new(8, 5), -1);
        Gap(Base, lower, 2);
        Gap(Base, upper, 5);
        Gap(lower, Circle(5, -1, 1), 2);
        Gap(upper, Circle(5, -1, 1), Math.Sqrt(45) - 1);
        Assert.Equal(3, Measurements.Radial(upper, new(5, 10), false).Length, 9);
        Assert.Equal(6, Measurements.Radial(lower, new(5, 10), true).Length, 9);
    }

    [Fact]
    public void SegmentPickerRespectsLayersAndMeasurementMode()
    {
        var index = new MeasureSnap([
            new Entity(1, "LINE", "CUT", "", [Base], 0, 0, "", false),
            new Entity(2, "CIRCLE", "MARK", "", [Circle(5, 2, 2)], 0, 0, "", false)
        ]);
        var visible = new HashSet<string>();
        P p = new(5, 0);
        Assert.True(index.PickSegment(p, .01, visible, MeasureMode.Angle)!.Value.Edge.Line);
        Assert.False(index.PickSegment(p, .01, visible, MeasureMode.Diameter)!.Value.Edge.Line);
        Assert.Null(index.PickSegment(p, .01, new HashSet<string> { "MARK" }, MeasureMode.Radius));
        Assert.Null(index.PickSegment(p, .01, visible, MeasureMode.Angle, 0));
    }

    [Fact]
    public void InvalidSelections()
    {
        Assert.Throws<ArgumentException>(() => Measurements.AngleDegrees(Base, Circle(0, 0, 5)));
        Assert.Throws<ArgumentException>(() => Measurements.Gap(Base, default));
        Assert.Throws<ArgumentException>(() => Measurements.Radial(Base, default, true));
    }
}
