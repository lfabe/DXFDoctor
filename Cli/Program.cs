using System.Globalization;
using System.Text;
using System.Text.Json;
using Doctor;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 0 || args is ["--help"] or ["-h"])
{
    Console.WriteLine($$"""
        DXF Doctor {{ReleaseCheck.Installed}}
        DXFDoctor.Cli INPUT --out NEW_DIR [параметры]
          INPUT                DXF или папка, без подпапок
          --cut СЛОЙ           назначить резку, например --cut 0
          --engrave СЛОЙ       назначить гравировку
          --ignore СЛОЙ        вспомогательный слой
          --mm                 задать мм, конфликт с заголовком блокирует экспорт
          --clean              точные дубликаты и объединяемые наложения
          --mark "{n} {file}"  шаблон маркировки, одна строка на DXF
          --start 1            первый номер
          --height 4           высота в мм
          --margin 2           отступ в мм
          --export             записать проверенные копии DXF + JSON
          --watch              следить за папкой до Ctrl+C, отчёты по партиям
        По умолчанию создаются только summary.json и summary.xlsx в новой папке.
        Коды выхода: 0 — готово, 1 — есть пропуски, 2 — ошибка запуска, 130 — отмена.
        """);
    return args.Length == 0 ? 2 : 0;
}
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
try
{
    var options = Options.Parse(args);
    return options.Run(stop.Token);
}
catch (OperationCanceledException) { return 130; }
catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }

sealed record Options(string Input, string Output, Profile Profile, Marking? Label, bool Clean, bool Export, bool Watch)
{
    public static Options Parse(string[] args)
    {
        string input = Path.GetFullPath(args[0]);
        Dictionary<string, Role> layers = [];
        Dictionary<string, string> options = [];
        for (int i = 1; i < args.Length; i++)
        {
            string key = args[i];
            string Value() => ++i < args.Length && !args[i].StartsWith("--") && !string.IsNullOrWhiteSpace(args[i])
                ? args[i] : throw new ArgumentException("Нужно значение " + key);
            switch (key)
            {
                case "--cut": layers.Add(Value(), Role.Cut); break;
                case "--engrave": layers.Add(Value(), Role.Engrave); break;
                case "--ignore": layers.Add(Value(), Role.Construction); break;
                case "--out" or "--mark" or "--start" or "--height" or "--margin": options.Add(key, Value()); break;
                case "--clean" or "--export" or "--watch" or "--mm": options.Add(key, ""); break;
                default: throw new ArgumentException("Неизвестный параметр " + key);
            }
        }
        if (!options.TryGetValue("--out", out string? output)) throw new ArgumentException("Укажите новую папку --out.");
        bool watch = options.ContainsKey("--watch");
        if (!Directory.Exists(input) && (watch || !File.Exists(input) || !input.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Укажите папку с DXF или один файл DXF. Для --watch нужна папка.");
        output = Path.GetFullPath(output);
        if (File.Exists(output) || Directory.Exists(output)) throw new IOException("Папка результатов должна быть новой.");
        Marking? marking = null;
        if (options.TryGetValue("--mark", out var text))
        {
            double Mm(string name, string fallback) => double.Parse(options.GetValueOrDefault(name, fallback).Replace(',', '.'),
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            marking = new(text, Mm("--height","4"), Mm("--margin","2"),
                Start: int.Parse(options.GetValueOrDefault("--start","1"), CultureInfo.InvariantCulture));
            marking.Expand("A.dxf", 0);
        }
        else if (options.Keys.Any(k => k is "--start" or "--height" or "--margin"))
            throw new ArgumentException("Для параметров маркировки нужен --mark.");
        return new(input, output, new(layers, options.ContainsKey("--mm") ? 1 : null), marking,
            options.ContainsKey("--clean"), options.ContainsKey("--export"), watch);
    }

    public int Run(CancellationToken ct)
    {
        if (!Watch) return Process([Input], Output, Label, ct);
        Directory.CreateDirectory(Output);
        Console.WriteLine("Наблюдение за " + Input + " · Ctrl+C для остановки");
        var previous = new Dictionary<string, (long, DateTime)>();
        var done = new Dictionary<string, (long, DateTime)>();
        int batch = 0, count = 0;
        while (!ct.IsCancellationRequested)
        {
            // A file must have the same length and write timestamp on two scans.
            var current = new Dictionary<string, (long, DateTime)>();
            foreach (var file in new DirectoryInfo(Input).EnumerateFiles("*.dxf"))
            {
                ct.ThrowIfCancellationRequested();
                try { current[file.FullName] = (file.Length, file.LastWriteTimeUtc); }
                catch (FileNotFoundException) { }
            }
            static bool Readable(string path)
            {
                try { using var stream = File.OpenRead(path); return true; }
                catch (IOException) { return false; } // writer still holds the file or it was moved
            }
            var stable = current.Keys.Where(p => previous.GetValueOrDefault(p) == current[p] &&
                done.GetValueOrDefault(p) != current[p] && Readable(p)).Order(StringComparer.OrdinalIgnoreCase).Take(Batch.MaxFiles).ToArray();
            if (stable.Length > 0)
            {
                var folder = Path.Combine(Output, (++batch).ToString("D5"));
                var mark = Label == null ? null : Label with { Start = checked(Label.Start + count) };
                Process(stable, folder, mark, ct);
                count += stable.Length;
                foreach (var path in stable) done[path] = current[path];
            }
            foreach (var path in done.Keys.Except(current.Keys).ToArray()) done.Remove(path);
            previous = current;
            if (ct.WaitHandle.WaitOne(2000)) ct.ThrowIfCancellationRequested();
        }
        ct.ThrowIfCancellationRequested();
        return 130;
    }

    int Process(string[] inputs, string folder, Marking? label, CancellationToken ct)
    {
        var rows = Batch.Load(inputs, Profile, ct: ct);
        if (rows.Length == 0) throw new InvalidOperationException("Не найдено DXF.");
        Directory.CreateDirectory(folder);
        var errors = new Dictionary<BatchItem,string>();
        void Apply(BatchProposal[] proposals)
        {
            foreach (var p in proposals.Where(p => p.Error != null)) errors[p.Item] = p.Error!;
            Batch.Apply(proposals.Where(p => !errors.ContainsKey(p.Item)).ToArray());
        }
        if (Clean) Apply(Batch.Preview(rows, false, ct: ct));
        if (label != null) Apply(Batch.PreviewMarks(rows, label, ct: ct));
        foreach (var item in rows)
        {
            if (!item.Ready) errors.TryAdd(item, item.Error ?? (item.Pending ? "Укажите --cut 0." : item.StatusText));
            if (errors.TryGetValue(item, out var reason)) item.SkipExport(reason);
        }
        var ready = rows.Where(i => !errors.ContainsKey(i)).ToArray();
        BatchItem.RefreshMatches(ready, ct);
        if (Export)
        {
            Batch.Export(ready, Path.Combine(folder, "DXF"), ct: ct);
            foreach (var item in ready.Where(i => i.Saved == null)) errors[item] = item.Output;
        }
        var summary = new
        {
            Files = rows.Length, Skipped = errors.Count, Exported = rows.Count(i => i.Saved != null),
            Results = rows.Select(i => new
            {
                i.Path, i.Match, i.Pending, Error = errors.GetValueOrDefault(i),
                Output = i.Saved == null ? null : i.Output, i.Check?.Status, i.Check?.Issues,
                i.Check?.Metrics.CutLengthMm, i.Check?.Metrics.EngravingLengthMm, i.Review?.Current.State.Changes
            })
        };
        using (var file = new FileStream(Path.Combine(folder, "summary.json"), FileMode.CreateNew))
            JsonSerializer.Serialize(file, summary, Reports.Json);
        BatchWorkbook.Save(Path.Combine(folder, "summary.xlsx"), rows, ct);
        Console.WriteLine($"Файлов {rows.Length} · пропущено {errors.Count} · экспорт {summary.Exported} · {folder}");
        return errors.Count > 0 ? 1 : 0;
    }
}
