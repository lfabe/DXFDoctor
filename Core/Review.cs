using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;

namespace Doctor;

public sealed record Revision(State State, Result Check);
public sealed record Preview(Revision Before, Revision After, Change[] Changes)
{
    public string MarkSummary => Changes[0].Mark is MarkInfo m ?
        $"«{m.Text}» · DD_MARK\nВысота {m.HeightMm:0.###} мм · отступ {m.MarginMm:0.###} мм\n" +
        $"Поворот {(m.Vertical ? 90 : 0)}° · штрихов {Changes[0].Affected.Length}\n" +
        $"Гравировка   {Before.Check.Metrics.EngravingLengthMm:0.###} → {After.Check.Metrics.EngravingLengthMm:0.###} мм" : "";

    public string OptimizationSummary =>
        $"Сегменты   {Before.Check.Metrics.Segments} → {After.Check.Metrics.Segments}\n" +
        $"Резка   {Before.Check.Metrics.CutLengthMm:0.####} → {After.Check.Metrics.CutLengthMm:0.####} мм\n" +
        $"Площадь   {Before.Check.Metrics.CutAreaMm2:0.####} → {After.Check.Metrics.CutAreaMm2:0.####} мм²\n" +
        $"Допуск   {Changes[0].ToleranceMm:G8} мм\n" +
        $"Макс. отклонение   {Changes.Max(c => c.DeviationMm):G8} мм\n" +
        $"Замечания   {Before.Check.Issues.Length} → {After.Check.Issues.Length}";
}

public sealed class Review
{
    public Sheet? Sheet { get; set; }
    public Pricing? Pricing { get; set; }
    public CostResult? Estimate(Revision? revision = null, bool pending = false)
        => Pricing?.Calculate((revision ?? Current).Check, Profile.Scale(Document), Sheet, pending);
    public Document Document
    {
        get;
    }
    public Profile Profile
    {
        get;
    }
    public Revision Initial
    {
        get;
    }
    public Revision Current
    {
        get; private set;
    }
    readonly Stack<Revision> undo = new(), redo = new();
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public Review(Document doc, Profile profile, CancellationToken ct = default)
    {
        Document = doc;
        Profile = profile with
        {
            Layers = new(profile.Layers)
        };
        Initial = Current = new(doc.Initial, Inspector.Run(doc, doc.Initial, Profile, ct));
        Sheet = Profile.Dfm?.Stock;
    }
    public Review WithDfm(DfmProfile? profile, CancellationToken ct = default) => new(this, profile, ct);
    // Preserve geometry, source identity and undo/redo when only process limits change.
    Review(Review source, DfmProfile? profile, CancellationToken ct)
    {
        Document = source.Document;
        Profile = source.Profile with { Dfm = profile };
        Profile.Validate();
        Sheet = profile?.Stock ?? source.Sheet;
        Pricing = source.Pricing;
        var cache = new Dictionary<Revision, Revision>(ReferenceEqualityComparer.Instance);
        Revision Update(Revision revision)
        {
            ct.ThrowIfCancellationRequested();
            if (!cache.TryGetValue(revision, out var result))
                cache[revision] = result = new(revision.State, Dfm.Check(revision.Check, profile, Profile.Scale(Document), ct));
            return result;
        }
        Initial = Update(source.Initial);
        Current = Update(source.Current);
        foreach (var rev in source.undo.Reverse()) undo.Push(Update(rev));
        foreach (var rev in source.redo.Reverse()) redo.Push(Update(rev));
    }
    public void Undo()
    {
        if (undo.TryPop(out var old))
        {
            redo.Push(Current);
            Current = old;
        }
    }
    public void Redo()
    {
        if (redo.TryPop(out var next))
        {
            undo.Push(Current);
            Current = next;
        }
    }
    public void Apply(Preview plan)
    {
        if (!ReferenceEquals(Current, plan.Before))
            throw new InvalidOperationException("Предпросмотр устарел.");
        undo.Push(Current);
        redo.Clear();
        Current = plan.After;
    }
    public Preview Prepare(Issue? single, CancellationToken ct = default) =>
        PrepareCore(single, single?.Fix == ActionKind.TrimReturn, ct);

    public Preview PrepareReturns(CancellationToken ct = default) => PrepareCore(null, true, ct);
    public Preview? Optimize(OptimizationOptions options, CancellationToken ct = default)
        => Optimizer.Prepare(this, options, ct);

    Preview PrepareCore(Issue? single, bool trimReturns, CancellationToken ct)
    {
        var before = Current;
        if (single != null && (!before.Check.Issues.Contains(single) || single.Fix == ActionKind.None))
            throw new InvalidOperationException("Нет доступного исправления.");
        var revision = before;
        var changes = new List<Change>();
        for (int pass = 0; pass < 64; pass++)
        {
            ct.ThrowIfCancellationRequested();
            var objects = revision.State.Entities.ToDictionary(o => o.Id);
            var used = new HashSet<int>();
            int prev = changes.Count;
            foreach (var f in revision.Check.Issues)
            {
                if (single != null && single != f || f.Fix == ActionKind.None || single == null && f.Fix == ActionKind.Close ||
                    (f.Fix == ActionKind.TrimReturn) != trimReturns)
                    continue;
                var ids = f.Ids!;
                if (used.Contains(ids[0]) || used.Contains(ids[1]))
                    continue;
                var a = objects[ids[0]];
                var b = objects[ids[1]];
                if (f.Fix == ActionKind.TrimReturn)
                {
                    var line = a.Edges.Single();
                    var back = b.Edges.Single();
                    if (!a.Editable || !b.Editable || a.Type != "LINE" || b.Type != "LINE" ||
                        a.Layer != b.Layer || a.Attributes != b.Attributes || Profile.Of(a.Layer) != Role.Cut ||
                        !Profile.Clean || Profile.Scale(Document) is not double mm ||
                        !line.TryTrimReturn(back, out var tip, out var corner) || back.Length * mm > Profile.ReturnLimit)
                        throw new InvalidOperationException("Не удалось подтвердить возврат контура в пределах допуска.");
                    var trimmed = line.A == tip ? line with { A = corner } : line with { B = corner };
                    objects[a.Id] = a with { Edges = [trimmed] };
                    objects.Remove(b.Id);
                    changes.Add(new(f.Fix, f.Code, ids, b.Id, tip, corner, back.Length * mm,
                        $"Убрать возврат {back.Length * mm:0.########} мм · укоротить #{a.Id}, удалить #{b.Id}"));
                }
                else if (f.Fix == ActionKind.Close)
                {
                    var x = a.Edges.Single();
                    var from = f.At!.Value;
                    var to = f.Target!.Value;
                    var edge = x.A == from ? x with
                    {
                        A = to
                    } : x with
                    {
                        B = to
                    };
                    if (!x.Line || !x.End(from) || (from - to).Len() * Profile.Scale(Document) > Profile.Budget)
                        throw new InvalidOperationException("Превышен бюджет отклонения.");
                    objects[a.Id] = a with
                    {
                        Edges = [edge]
                    };
                    changes.Add(new(f.Fix, f.Code, ids, null, from, to, f.ValueMm!.Value,
                        $"Замкнуть контур · переместить конец #{a.Id} к #{b.Id}"));
                }
                else
                {
                    bool merge = f.Fix == ActionKind.Merge;
                    if (merge)
                    {
                        var x = a.Edges.Single();
                        var y = b.Edges.Single();
                        if (!x.CanMerge(y))
                            throw new InvalidOperationException("Нет точной коллинеарности.");
                        objects[a.Id] = a with
                        {
                            Edges = [x.Union(y)]
                        };
                    }
                    objects.Remove(b.Id);
                    changes.Add(new(f.Fix, f.Code, ids, b.Id, null, null, 0, merge ?
                        $"Объединить отрезки #{a.Id} и #{b.Id}" : $"Удалить #{b.Id} · копия #{a.Id}"));
                }
                used.Add(a.Id);
                used.Add(b.Id);
            }
            if (changes.Count == prev)
                break;
            var state = new State(revision.State.Entities.Where(o => objects.ContainsKey(o.Id)).Select(o => objects[o.Id]).ToArray(),
                [.. before.State.Changes, .. changes]);
            var result = Inspector.Run(Document, state, Profile, ct);
            revision = new(state, result);
            if (single != null || trimReturns)
                break;
            if (pass == 63)
                throw new InvalidOperationException("Слишком много зависимых исправлений. Выберите отдельный объект.");
        }
        if (changes.Count == 0)
            throw new InvalidOperationException("Безопасных исправлений нет.");
        bool close = single?.Fix == ActionKind.Close;
        var old = before.Check;
        var now = revision.Check;
        static string Key(Issue x) => x.Code + "|" + string.Join(",", x.Ids ?? []);
        var prior = old.Issues.CountBy(Key).ToDictionary();
        foreach (var i in now.Issues)
        {
            if (i.IsDfm || !close && !trimReturns && i.Level == Level.Warning)
                continue;
            var key = Key(i);
            if (!prior.TryGetValue(key, out var left) || left == 0)
                throw new InvalidOperationException("Операция выявляет новый дефект " + i.Code + " · " + i.Text + ". Изменения отклонены.");
            prior[key]--;
        }
        var usedByReturns = trimReturns ? changes.SelectMany(c => c.Affected).ToHashSet() : [];
        if (trimReturns && (old.Metrics.FreeEnds != now.Metrics.FreeEnds ||
            old.Metrics.Components != now.Metrics.Components ||
            old.Metrics.Intersections - now.Metrics.Intersections != changes.Count ||
            now.Issues.Any(i => !i.IsDfm && i.Ids?.Any(usedByReturns.Contains) == true)))
            throw new InvalidOperationException("Повторная проверка не подтвердила устранение возврата без новых дефектов.");
        if (close && (old.Metrics.FreeEnds - now.Metrics.FreeEnds != 2 ||
            old.Metrics.Components != now.Metrics.Components ||
            now.Metrics.Intersections > old.Metrics.Intersections ||
            now.Issues.Any(i => i.Ids?.Contains(single!.Ids![0]) == true && i.Code is "GEO-006" or "GEO-007" or "GEO-010" or "GEO-015")))
            throw new InvalidOperationException("Нельзя подтвердить безопасное замыкание контура.");
        return new(before, revision, changes.ToArray());
    }
}

public static class Reports
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };
    static byte[] Build(Review review, Document? output = null, Result? verified = null, string? target = null)
    {
        var doc = review.Document;
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            Engine = $"DXF Doctor {typeof(Reports).Assembly.GetName().Version!.ToString(3)}",
            Schema = 1,
            Scope = "ENTITIES XY · LINE ARC CIRCLE LWPOLYLINE POLYLINE 2D SPLINE (контрольные точки и узлы) · Construction исключён из геометрической проверки",
            NumericEpsilonDrawingUnits = Edge.Eps,
            Source = new
            {
                doc.Path,
                doc.Hash,
                doc.Version,
                doc.EncodingName,
                doc.UnitMm
            },
            review.Profile,
            EffectiveUnitMm = review.Profile.Scale(doc),
            Estimate = review.Pricing == null ? null : new
            {
                Currency = "RUB",
                review.Pricing.Tariff,
                review.Pricing.Quantity,
                Before = review.Estimate(review.Initial),
                After = review.Estimate()
            },
            Production = new
            {
                review.Sheet,
                Before = ProductionStats.Calculate(review.Initial.Check, review.Profile.Scale(doc), review.Sheet),
                After = ProductionStats.Calculate(review.Current.Check, review.Profile.Scale(doc), review.Sheet)
            },
            Before = review.Initial.Check,
            After = review.Current.Check,
            review.Current.State.Changes,
            Objects = review.Current.State.Entities.Select((e, i) => new { e.Id, e.Handle, e.Layer, e.Type, OutputId = output == null ? (int?)null : i + 1 }),
            Export = output == null ? null : new
            {
                Path = target,
                output.Hash,
                Reopened = verified
            },
        }, Json);
    }
    public static void Save(Review review, string path)
    {
        Dxf.VerifySource(review.Document);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew))
                file.Write(Build(review));
            File.Move(tmp, path);
        }
        finally { File.Delete(tmp); }
    }
    public static Result Export(Review review, string path, bool acceptDraft = false, CancellationToken ct = default)
    {
        path = Path.GetFullPath(path);
        string report = Path.ChangeExtension(path, ".json");
        var doc = review.Document;
        var rev = review.Current;
        if (!path.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase) || File.Exists(path) || File.Exists(report)
            || path.Equals(doc.Path, StringComparison.OrdinalIgnoreCase) || report.Equals(doc.Path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Укажите новое имя DXF. DXF и одноимённый JSON должны быть свободны.");
        if (doc.Problems.Length > 0 || rev.Check.Incomplete)
            throw new InvalidOperationException("Проверка неполная. Доступен только отчёт.");
        if (rev.Check.Blocking && !(acceptDraft && review.Profile.Draft))
            throw new InvalidOperationException("Есть блокирующие ошибки. Разрешён только явно подтверждённый черновик.");
        Dxf.VerifySource(doc);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string tmpReport = tmp + ".json";
        try
        {
            ct.ThrowIfCancellationRequested();
            var bytes = Dxf.Write(doc, rev.State);
            using (var stream = new FileStream(tmp, FileMode.CreateNew))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            var reopened = Dxf.Open(tmp, ct);
            if (reopened.Hash != Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
                || reopened.Version != doc.Version || reopened.UnitMm != doc.UnitMm || reopened.Problems.Length != 0
                || reopened.Original.Length != rev.State.Entities.Length)
                throw new InvalidDataException("Повторное чтение не подтвердило целостность DXF.");
            for (int i = 0; i < reopened.Original.Length; i++)
            {
                var a = reopened.Original[i];
                var b = rev.State.Entities[i];
                if (a.Layer != b.Layer || a.Handle != b.Handle || a.Type != b.Type || a.Attributes != b.Attributes
                    || a.Spline?.Length != b.Spline?.Length || !a.Edges.SequenceEqual(b.Edges))
                    throw new InvalidDataException("Не совпали данные объекта #" + b.Id);
            }
            var result = Inspector.Run(reopened, reopened.Initial, review.Profile, ct);
            if (result.Status != rev.Check.Status || result.Incomplete ||
                !result.Issues.Select(i => i.Code).SequenceEqual(rev.Check.Issues.Select(i => i.Code)))
                throw new InvalidDataException("Результат проверки экспорта изменился.");
            using (var stream = new FileStream(tmpReport, FileMode.CreateNew))
            {
                stream.Write(Build(review, reopened, result, path));
                stream.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, path);
            try
            {
                File.Move(tmpReport, report);
            }
            catch { throw new IOException("DXF записан, но отчёт сохранить не удалось. Экспорт не завершён."); }
            return result;
        }
        finally
        {
            File.Delete(tmp);
            File.Delete(tmpReport);
        }
    }
}
