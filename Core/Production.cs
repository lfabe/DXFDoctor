namespace Doctor;

public sealed record Material(string Name, double DensityKgM3)
{
    public static IReadOnlyList<Material> Catalogue { get; } = Array.AsReadOnly<Material>(
    [
        new("Сталь", 7850),
        new("Нержавеющая сталь 304", 7930),
        new("Алюминий", 2700),
        new("Медь", 8960),
        new("Латунь", 8500),
        new("Титан", 4510)
    ]);
}

public sealed record Sheet(string Material, double DensityKgM3, double ThicknessMm)
{
    public bool IsValid => !string.IsNullOrWhiteSpace(Material)
        && DensityKgM3 is > 0 and <= 100000 && ThicknessMm is > 0 and <= 10000;
}

public sealed record ProductionStats(double? WidthMm, double? HeightMm, double? BlankAreaMm2,
    double? UtilizationPercent, int? OutsideContours, int? EstimatedPierces, double? MassKg)
{
    public static ProductionStats Calculate(Result result, double? scale, Sheet? sheet)
    {
        var m = result.Metrics;
        if (result.Incomplete || m.CutLengthMm == null || scale == null || m.CutBounds is not Box b)
            return new(null, null, null, null, null, null, null);

        double width = b.Width * scale.Value, height = b.Height * scale.Value;
        // The blank is one axis-aligned rectangle enclosing all cut paths.
        double? blank = width > 0 && height > 0 ? width * height : null;
        double? area = result.Blocking ? null : m.CutAreaMm2;
        var loops = area == null ? null : m.Nesting;
        double? mass = sheet is { IsValid: true }
            ? area * sheet.ThicknessMm * sheet.DensityKgM3 / 1e9
            : null;
        return new(width, height, blank, area * 100 / blank,
            loops?.Count(c => c.Depth % 2 == 0), loops?.Length, mass);
    }
}
