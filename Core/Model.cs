namespace Doctor;

public enum Role
{
    Unassigned, Cut, Engrave, Construction
}
public enum Level
{
    Error, Warning, Incomplete
}
public enum ActionKind
{
    None, Duplicate, Merge, Close, TrimReturn, Optimize, Mark
}
public enum Status
{
    Incomplete, Failed, Warnings, Passed
}
public record Profile(Dictionary<string, Role> Layers, double? UnitMm = null, double Near = 0.001,
    double Gap = 0.1, double Short = 0.05, double Budget = 0.05, bool ClosedCut = true,
    bool Clean = true, bool Join = true, bool Draft = true, double ReturnLimit = 0.5)
{
    public string Name => "Лазерная резка";
    public int Version => 2;
    public DfmProfile? Dfm { get; init; }
    public Role Of(string layer) => Layers.GetValueOrDefault(layer, layer == Marking.Layer ? Role.Engrave : Role.Unassigned);
    public double? Scale(Document doc) => UnitMm ?? doc.UnitMm;
    public void Validate()
    {
        Dfm?.Validate();
        if (new[] { Near, Gap, Short, Budget, ReturnLimit }.Any(v => !double.IsFinite(v) || v < 0 || v > 1000)
            || UnitMm is not (null or 1 or 25.4 or 10 or 1000)
            || Layers == null || Layers.Values.Any(r => !Enum.IsDefined(r)))
            throw new ArgumentException("Проверьте профиль. Пороги задаются в диапазоне 0–1000 мм.");
    }
}
public record Issue(string Code, Level Level, string Text, P? At = null, int[]? Ids = null,
    double? ValueMm = null, double? LimitMm = null, ActionKind Fix = ActionKind.None, P? Target = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SpanMeasurement? OverlapSpan { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? AngleDegrees { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? MinAngleDegrees { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDfm => Code.StartsWith("DFM-", StringComparison.Ordinal);
    [System.Text.Json.Serialization.JsonIgnore]
    public string Measurement => AngleDegrees != null ? $"{AngleDegrees:0.####}° < {MinAngleDegrees:0.####}°" :
        ValueMm is double v && LimitMm is double limit ? $"{v:0.######} {(Code == "DFM-006" ? ">" : "<")} {limit:0.######} мм" : "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string DfmMeasurement => IsDfm ? Measurement : "";
    public string Symbol => Level switch { Level.Error => "×", Level.Warning => "!", _ => "?" };
}
public record Contour(int[] Objects, int Depth, double AreaMm2)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Edge[] Path { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public int[] PathIds { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public bool MaterialLeft { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int Parent { get; init; } = -1;
}
public record Metrics(int Objects, int Segments, int Components, int FreeEnds, int Intersections,
    Box? Bounds, Dictionary<string, double>? LengthMm, double? CutLengthMm, double? CutAreaMm2, int? Holes, Contour[]? Nesting,
    Box? CutBounds, double? EngravingLengthMm)
{
    internal bool HasCutSpline { get; init; }
}
public record Result(Issue[] Issues, Metrics Metrics)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string DfmStatus => Issues.Any(i => i.Code == "DFM-000") ? "Неполная" :
        Issues.Count(i => i.IsDfm) is > 0 and var n ? $"Внимание · {n}" : "Пройдено";
    public bool Incomplete => Issues.Any(i => i.Level == Level.Incomplete);
    public bool Blocking => Issues.Any(i => i.Level == Level.Error);
    public Status Status => Incomplete ? Status.Incomplete : Blocking ? Status.Failed
        : Issues.Length > 0 ? Status.Warnings : Status.Passed;
}
public record Entity(int Id, string Type, string Layer, string Handle, Edge[] Edges,
    int Start, int End, string Attributes, bool Editable)
{
    public P? Anchor => Edges.Length == 0 ? null : Edges[0].A;
    internal SplineMeasure? Spline { get; init; }
    public double Length => Spline?.Length ?? Edges.Sum(e => e.Length);
    internal string? Replacement { get; init; }
}
public record Change(ActionKind Kind, string Rule, int[] Affected, int? Removed,
    P? From, P? To, double DeviationMm, string Description)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? ToleranceMm { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? SavedSegments { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MarkInfo? Mark { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int[]? RemovedIds => Kind == ActionKind.Optimize && Affected.Length > 1 ? Affected[1..] : null;
}
public record State(Entity[] Entities, Change[] Changes);
public record Document(string Path, string Hash, string Version, double? UnitMm, string EncodingName,
    string Source, Tag[] Tags, Entity[] Original, Issue[] Problems)
{
    public State Initial => new(Original, []);
    public string[] Layers => Original.Select(o => o.Layer).Distinct().Order(StringComparer.Ordinal).ToArray();
}
public record Tag(int Code, string Value, int Offset, int DataStart, int DataEnd);
