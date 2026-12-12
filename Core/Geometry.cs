using static System.Math;

namespace Doctor;

public readonly record struct P(double X, double Y)
{
    public static P operator +(P a, P b) => new(a.X + b.X, a.Y + b.Y);
    public static P operator -(P a, P b) => new(a.X - b.X, a.Y - b.Y);
    public static P operator *(P a, double k) => new(a.X * k, a.Y * k);
    public double Dot(P b) => X * b.X + Y * b.Y;
    public double Cross(P b) => X * b.Y - Y * b.X;
    public double Len() => Sqrt(Dot(this));
    public P Left() => new(-Y, X);
    public static P Polar(double a) => new(Cos(a), Sin(a));
    public override string ToString() => $"{X:0.######}  /  {Y:0.######}";
}
public readonly record struct Box(double L, double B, double R, double T)
{
    public static Box Of(P p) => new(p.X, p.Y, p.X, p.Y);
    public Box Add(P p) => new(Min(L, p.X), Min(B, p.Y), Max(R, p.X), Max(T, p.Y));
    public Box Union(Box b) => Add(new(b.L, b.B)).Add(new(b.R, b.T));
    public P Center => new((L + R) / 2, (B + T) / 2);
    public double Width => R - L;
    public double Height => T - B;
    public bool Overlaps(Box b, double e) => R + e >= b.L && b.R + e >= L && T + e >= b.B && b.T + e >= B;
}
public readonly record struct Edge(P A, P B, P C = default, double Radius = 0, double Sweep = 0)
{
    public const double Eps = 1e-8;
    public bool Line => Radius == 0;
    public bool Circle => Abs(Sweep) == Tau;
    public double Length => Line ? (B - A).Len() : Radius * Abs(Sweep);
    public static double Mod(double a) => (a % Tau + Tau) % Tau;
    public static double Angle(P v) => Atan2(v.Y, v.X);
    public static Edge Bulge(P a, P b, double k)
    {
        if (k == 0)
            return new(a, b);
        var center = (a + b) * 0.5 + (b - a).Left() * ((1 / k - k) / 4);
        return new(a, b, center, (a - center).Len(), 4 * Atan(k));
    }
    public P Point(double t) => Line ? A + (B - A) * t : C + P.Polar(Angle(A - C) + Sweep * t) * Radius;
    public bool OnArc(P p) => Circle || (p - A).Len() <= Eps || (p - B).Len() <= Eps ||
        Mod(Sign(Sweep) * (Angle(p - C) - Angle(A - C))) <= Abs(Sweep);
    public Box Bounds()
    {
        var b = Box.Of(A).Add(B);
        if (!Line)
        for (int i = 0; i < 4; i++)
        {
            var p = C + P.Polar(i * PI / 2) * Radius;
            if (OnArc(p))
                b = b.Add(p);
        }
        return b;
    }
    public double Distance(P p)
    {
        if (!Line)
            return OnArc(p) ? Abs((p - C).Len() - Radius) : Min((p - A).Len(), (p - B).Len());
        var d = B - A;
        return d.Len() == 0 ? (p - A).Len() : (Point(Clamp((p - A).Dot(d) / d.Dot(d), 0, 1)) - p).Len();
    }
    public bool End(P p) => !Circle && ((p - A).Len() <= Eps || (p - B).Len() <= Eps);
    public bool Same(Edge b, double tol)
    {
        if (Line != b.Line || Circle != b.Circle)
            return false;
        if (!Line && ((C - b.C).Len() > tol || Abs(Radius - b.Radius) > tol))
            return false;
        if (Circle)
            return true;
        bool forward = (A - b.A).Len() <= tol && (B - b.B).Len() <= tol;
        bool reverse = (A - b.B).Len() <= tol && (B - b.A).Len() <= tol;
        return (forward || reverse) && (Line || (Point(.5) - b.Point(.5)).Len() <= tol);
    }
    public bool Overlap(Edge b)
    {
        if (!Line || !b.Line)
            return false;
        var d = B - A;
        if (d.Cross(b.A - A) != 0 || d.Cross(b.B - A) != 0)
            return false;
        var x = d.Dot(b.A - A);
        var y = d.Dot(b.B - A);
        return Max(0, Min(x, y)) < Min(d.Dot(d), Max(x, y));
    }
    // For inspection only. Project onto the longer segment so that rounding
    // at the tip of a short return does not get extrapolated over the long edge.
    public SpanMeasurement? OverlapSpan(Edge other)
    {
        if (!Line || !other.Line) return null;
        // Preserve even sub-tolerance positive overlaps on an exact straight line.
        if (Overlap(other))
        {
            var origin = A;
            var d = B - origin;
            var sorted = new[] { A, B, other.A, other.B }.OrderBy(p => (p - origin).Dot(d)).ToArray();
            return new(sorted[1], sorted[2]);
        }
        var (axis, candidate) = Length >= other.Length ? (this, other) : (other, this);
        if (candidate.Length <= Eps) return null;
        var direction = (axis.B - axis.A) * (1 / axis.Length);
        var a = candidate.A - axis.A;
        var b = candidate.B - axis.A;
        const double maxAngleSine = 1e-8;
        if (Abs(direction.Cross(candidate.B - candidate.A)) > maxAngleSine * candidate.Length ||
            Abs(direction.Cross(a)) > Eps || Abs(direction.Cross(b)) > Eps)
            return null;

        double x = direction.Dot(a), y = direction.Dot(b);
        double lo = Max(0, Min(x, y)), hi = Min(axis.Length, Max(x, y));
        if (hi - lo <= Eps) return null;
        return new(axis.A + direction * lo, axis.A + direction * hi);
    }

    // A return starts at the very same tip and ends inside the longer line.
    // Keep the actual corner coordinate, not its projection onto the line.
    public bool TryTrimReturn(Edge back, out P tip, out P corner)
    {
        tip = corner = default;
        if (!Line || !back.Line || back.Length <= Eps || Length <= back.Length + Eps)
            return false;
        if (A == back.A || A == back.B) tip = A;
        else if (B == back.A || B == back.B) tip = B;
        else return false;
        corner = tip == back.A ? back.B : back.A;
        return !End(corner) && Distance(corner) <= Eps && OverlapSpan(back) is { } span &&
            Abs(span.Length - back.Length) <= Eps;
    }

    // An exact determinant of the stored binary64 coordinates protects the
    // edit path when rounded products cancel for nearly parallel segments.
    public bool CanMerge(Edge b)
    {
        if (!Overlap(b))
            return false;
        static System.Numerics.BigInteger Binary(double number)
        {
            long bits = BitConverter.DoubleToInt64Bits(number);
            int exp = (int)((bits >> 52) & 2047);
            long mantissa = bits & 0xFFFFFFFFFFFFF;
            if (exp > 0)
                mantissa |= 1L << 52;
            return new System.Numerics.BigInteger(bits < 0 ? -mantissa : mantissa) << Max(0, exp - 1);
        }
        var ax = Binary(A.X);
        var ay = Binary(A.Y);
        var dx = Binary(B.X) - ax;
        var dy = Binary(B.Y) - ay;
        bool Collinear(P p) => dx * (Binary(p.Y) - ay) == dy * (Binary(p.X) - ax);
        return Collinear(b.A) && Collinear(b.B);
    }
    public Edge Union(Edge b)
    {
        var d = B - A;
        var a = A;
        var points = new[] { A, B, b.A, b.B }.OrderBy(p => (p - a).Dot(d)).ToArray();
        return new(points[0], points[^1]);
    }
    public IEnumerable<(P Point, bool Tangent)> Hits(Edge b)
    {
        if (Line && b.Line)
        {
            var d = B - A;
            var f = b.B - b.A;
            var cross = d.Cross(f);
            if (cross == 0)
                yield break;
            var t = (b.A - A).Cross(f) / cross;
            var u = (b.A - A).Cross(d) / cross;
            if (t >= 0 && t <= 1 && u >= 0 && u <= 1)
                yield return (Point(t), false);
            yield break;
        }
        if (Line || b.Line)
        {
            var l = Line ? this : b;
            var c = Line ? b : this;
            var dir = (l.B - l.A) * (1 / l.Length);
            var h = (c.C - l.A).Dot(dir);
            var foot = l.A + dir * h;
            foreach (var hit in c.Chord(foot, dir))
                if (l.Distance(hit.Point) <= Eps)
                    yield return hit;
            yield break;
        }
        var len = (b.C - C).Len();
        if (len <= Eps)
        {
            if (Abs(Radius - b.Radius) <= Eps)
            {
                foreach (var p in new[] { A, B, b.A, b.B, Point(.5), b.Point(.5) })
                    if (OnArc(p) && b.OnArc(p))
                        yield return (p, true);
            }
            yield break;
        }
        var axis = (b.C - C) * (1 / len);
        var mid = C + axis * ((len * len + (Radius - b.Radius) * (Radius + b.Radius)) / (2 * len));
        foreach (var hit in Chord(mid, axis.Left()))
            if (b.OnArc(hit.Point))
                yield return hit;
    }
    private IEnumerable<(P Point, bool Tangent)> Chord(P mid, P dir)
    {
        var dist = (mid - C).Len();
        if (dist > Radius + Eps)
            yield break;
        var h = Sqrt(Max(0, (Radius - dist) * (Radius + dist)));
        if (h <= Eps || dist >= Radius)
        {
            if (OnArc(mid))
                yield return (mid, true);
        }
        else
        {
            if (OnArc(mid + dir * h))
                yield return (mid + dir * h, false);
            if (OnArc(mid - dir * h))
                yield return (mid - dir * h, false);
        }
    }
}
