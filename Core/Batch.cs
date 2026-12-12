namespace Doctor;

public sealed class BatchItem
{
    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public bool Included { get; set; } = true;
    public Review? Review { get; private set; }
    public string? Error { get; }
    public bool Pending { get; private set; }
    public string Match { get; internal set; } = "";
    public static void RefreshMatches(IReadOnlyList<BatchItem> items, CancellationToken ct = default)
    {
        var groups = PartMatcher.Find(items, ct);
        foreach (var item in items) item.Match = groups.GetValueOrDefault(item, "");
    }
    public string Output { get; internal set; } = "";
    public void SkipExport(string reason) => Output = "Пропущен · " + reason;
    public Revision? Saved { get; internal set; }
    public Result? Check => Review?.Current.Check;
    public bool Changed => Review is { CanUndo: true } && Review.Current.State != Saved?.State;
    public string DfmStatus => Review?.Profile.Dfm == null ? "—" : Check!.DfmStatus;
    public bool Ready => !Pending && Check is { Incomplete: false, Blocking: false };
    public ProductionStats? Stats => Review is { } r ? ProductionStats.Calculate(r.Current.Check, r.Profile.Scale(r.Document), r.Sheet) : null;
    public double? Length => Check is { Incomplete: false } check ? check.Metrics.CutLengthMm : null;
    public double? Area => Check?.Metrics.CutAreaMm2;
    public double? Mass => Stats?.MassKg;
    public CostResult? Estimate => Review?.Estimate(pending: Pending);
    public decimal? Cost => Estimate?.Amount?.Total;
    public int? Quantity => Review?.Pricing?.Quantity;
    public string? MarkText => Review?.Current.State.Changes.FirstOrDefault(c => c.Mark != null)?.Mark?.Text;
    public void SetSheet(Sheet? sheet)
    {
        if (Review == null || Review.Profile.Dfm?.Stock != null) return;
        Review.Sheet = sheet;
        Output = "";
    }
    public void SetPricing(Pricing? pricing)
    {
        if (Review == null) return;
        pricing?.Validate();
        Review.Pricing = pricing;
        Output = "";
    }
    public int? Pierces => Stats?.EstimatedPierces;
    public string Size => Stats is { WidthMm: double w, HeightMm: double h } ? $"{w:0.##} × {h:0.##}" : "—";
    public string StatusText => Check?.Status switch
    {
        Status.Failed => $"Ошибки · {Check.Issues.Count(i => i.Level == Level.Error)}",
        Status.Incomplete => "Не проверен",
        Status.Warnings => "Внимание",
        Status.Passed => Pending ? "Расчёт" : Changed ? "Исправлен" : "Пройдено",
        _ => "Не прочитан"
    };
    public string MaterialText => Review?.Sheet is Sheet s ? $"{s.Material} · {s.ThicknessMm:0.###} мм" : "—";
    public string Notes => Error ?? string.Join("\n", Check!.Issues.Select(i => i.Code + "   " + i.Text));

    internal BatchItem(string path, Review? review, bool pending, string? error)
    {
        Path = path;
        Review = review;
        Pending = pending;
        Error = error;
    }
    public void ConfirmCut() => Pending = false;
    public void SetDfm(Review next)
    {
        if (next.Document != Review?.Document || next.Current.State != Review.Current.State)
            throw new InvalidOperationException("Документ изменился.");
        Review = next;
        Output = "";
    }
    public void ClearMatch() => Match = "";
    public void Undo()
    {
        Review?.Undo();
        Output = "";
    }
    public void SetProfile(Review next)
    {
        if (next.Document != Review?.Document) throw new ArgumentException("Другой исходник.");
        next.Sheet = next.Profile.Dfm?.Stock ?? Review.Sheet;
        next.Pricing = Review.Pricing;
        Review = next;
        Pending = false;
        Saved = null;
        Output = "";
    }
}

public record BatchProposal(BatchItem Item, Preview? Plan, string? Error)
{
    public string Summary => Plan is { } p ? $"Замечания {p.Before.Check.Issues.Length} → {p.After.Check.Issues.Length}" : Error!;
}

public readonly record struct BatchSum(double? Value, int Known, int Total)
{
    public string Display(string unit, string format = "0.###") => Value == null ? "—" :
        $"{Value.Value.ToString(format)} {unit}" + (Known < Total ? $"  ({Known}/{Total})" : "");
}
public record BatchTotals(BatchSum Length, BatchSum Area, BatchSum Mass, BatchSum Pierces)
{
    public static BatchTotals Of(IReadOnlyCollection<BatchItem> rows)
    {
        BatchSum Sum(Func<BatchItem, double?> get)
        {
            var available = rows.Select(get).OfType<double>().ToArray();
            return new(available.Length == 0 ? null : available.Sum(), available.Length, rows.Count);
        }
        return new(Sum(i => i.Length), Sum(i => i.Area), Sum(i => i.Mass), Sum(i => i.Pierces));
    }
}

public static class Batch
{
    public const int MaxFiles = 500;
    const long MaxBytes = 256L * 1024 * 1024;
    static bool FileProblem(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or FormatException or ArithmeticException or NotSupportedException;

    public static BatchItem[] Load(IEnumerable<string> inputs, Profile defaults, IReadOnlyList<BatchItem>? existing = null,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var rows = new List<BatchItem>(existing ?? []);
        var seen = rows.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        long bytes = rows.Sum(i => (long)(i.Review?.Document.Source.Length ?? 0));
        foreach (var input in inputs)
        {
            ct.ThrowIfCancellationRequested();
            IEnumerable<string> paths = Directory.Exists(input) ?
                Directory.EnumerateFiles(input, "*.dxf").Take(MaxFiles + 1).Order(StringComparer.OrdinalIgnoreCase) : [input];
            foreach (var path in paths)
            {
                ct.ThrowIfCancellationRequested();
                string full = Path.GetFullPath(path);
                if (!string.Equals(Path.GetExtension(full), ".dxf", StringComparison.OrdinalIgnoreCase) || !seen.Add(full)) continue;
                if (rows.Count >= MaxFiles) throw new InvalidOperationException($"Откройте не более {MaxFiles} файлов за раз.");
                progress?.Report($"{rows.Count + 1}   {Path.GetFileName(full)}");
                try
                {
                    if (bytes + new FileInfo(full).Length > MaxBytes)
                        throw new InvalidDataException("Превышен размер пакета 256 МиБ. Откройте файл отдельно.");
                    var doc = Dxf.Open(full, ct);
                    var p = defaults with { Layers = new(defaults.Layers) };
                    bool pending = doc.Layers.Where(l => l != Marking.Layer).ToArray() is ["0"] && p.Of("0") == Role.Unassigned;
                    if (pending) p.Layers["0"] = Role.Cut;
                    var review = new Review(doc, p, ct);
                    rows.Add(new(full, review, pending, null));
                    bytes += doc.Source.Length;
                }
                catch (Exception e) when (FileProblem(e)) { rows.Add(new(full, null, false, e.Message)); }
            }
        }
        return rows.ToArray();
    }

    public static BatchProposal[] Preview(IEnumerable<BatchItem> rows, bool returns,
        IProgress<string>? progress = null, CancellationToken ct = default, OptimizationOptions? optimization = null)
    {
        var plans = new List<BatchProposal>();
        foreach (var item in rows.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            if (item.Pending || item.Review is not { } r || r.Current.Check.Incomplete) continue;
            if (optimization != null && r.Current.Check.Metrics.Nesting == null) continue;
            if (optimization == null && !r.Current.Check.Issues.Any(i => returns ? i.Fix == ActionKind.TrimReturn :
                i.Fix is ActionKind.Duplicate or ActionKind.Merge)) continue;
            progress?.Report(item.Name);
            try
            {
                Dxf.VerifySource(r.Document);
                var plan = optimization != null ? r.Optimize(optimization, ct) : returns ? r.PrepareReturns(ct) : r.Prepare(null, ct);
                if (plan != null) plans.Add(new(item, plan, null));
            }
            catch (Exception e) when (FileProblem(e)) { plans.Add(new(item, null, e.Message)); }
        }
        return plans.ToArray();
    }

    public static BatchProposal[] PreviewMarks(IEnumerable<BatchItem> rows, Marking marking,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        return rows.Distinct().Select((item, index) =>
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(item.Name);
            if (!item.Ready) return new BatchProposal(item, null, item.Error ??
                (item.Pending ? "Подтвердите резку на слое «0»." : "Устраните ошибки и завершите проверку."));
            try
            {
                Dxf.VerifySource(item.Review!.Document);
                return new BatchProposal(item, marking.Prepare(item.Review, index, ct), null);
            }
            catch (Exception e) when (FileProblem(e)) { return new BatchProposal(item, null, e.Message); }
        }).ToArray();
    }

    public static void Apply(IReadOnlyList<BatchProposal> proposals)
    {
        var seen = new HashSet<BatchItem>();
        foreach (var entry in proposals.Where(p => p.Plan != null))
        {
            if (!seen.Add(entry.Item) || entry.Item.Pending || !ReferenceEquals(entry.Plan!.Before, entry.Item.Review?.Current))
                throw new InvalidOperationException("Предпросмотр устарел.");
            Dxf.VerifySource(entry.Item.Review!.Document);
        }
        foreach (var entry in proposals.Where(p => p.Plan != null))
        {
            entry.Item.Review!.Apply(entry.Plan!);
            entry.Item.Output = "";
        }
    }

    public static int Export(IEnumerable<BatchItem> rows, string folder, IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var items = rows.Distinct().ToArray();
        if (items.Any(i => string.Equals(Path.GetDirectoryName(i.Path), destination, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Выберите отдельную папку для результатов.");
        Directory.CreateDirectory(destination);
        int saved = 0;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(item.Name);
            if (!item.Ready)
            {
                item.Output = item.Pending ? "Подтвердите резку" : "Пропущен · " + item.StatusText;
                continue;
            }
            try
            {
                var r = item.Review!;
                string stem = Path.GetFileNameWithoutExtension(item.Name) + "_checked";
                var target = Path.Combine(destination, stem + ".dxf");
                for (int n = 2; File.Exists(target) || File.Exists(Path.ChangeExtension(target, ".json")); n++)
                {
                    ct.ThrowIfCancellationRequested();
                    target = Path.Combine(destination, $"{stem}_{n}.dxf");
                }
                Reports.Export(r, target, ct: ct);
                item.Saved = r.Current;
                item.Output = target;
                saved++;
            }
            catch (Exception e) when (FileProblem(e)) { item.Output = "Ошибка · " + e.Message; }
        }
        return saved;
    }
}
