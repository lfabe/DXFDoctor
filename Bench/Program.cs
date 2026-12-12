using Doctor;
using System.Diagnostics;
using System.Text;

var folder = Directory.CreateDirectory("artifacts/verified");
foreach (var dir in args)
    foreach (var path in Directory.EnumerateFiles(dir, "*.dxf").Order())
    {
        try
        {
            var doc = Dxf.Open(path);
            var profile = new Profile(doc.Layers.ToDictionary(l => l, l => l is "MARK" or Marking.Layer ? Role.Engrave : Role.Cut), doc.UnitMm ?? 1);
            var r = new Review(doc, profile);
            var issues = r.Current.Check.Issues;
            Console.WriteLine($"{Path.GetFileName(path)} {doc.Version} {doc.EncodingName} L={string.Join("/", doc.Layers)} {doc.Original.Length} obj {string.Join(" ", doc.Original.GroupBy(o => o.Type).Select(g => g.Key + "=" + g.Count()))}");
            Console.WriteLine($"  {r.Current.Check.Status} " + string.Join(", ", issues.GroupBy(i => i.Code).Select(g => $"{g.Key} x{g.Count()} {g.First().Text}")));
            if (!r.Current.Check.Incomplete)
            {
                if (!Dxf.Write(doc, r.Initial.State).SequenceEqual(File.ReadAllBytes(path)))
                    throw new Exception("byte mismatch");
                var test = Directory.CreateTempSubdirectory();
                try
                {
                    Reports.Export(r, Path.Combine(test.FullName, "roundtrip.dxf"), true);
                }
                finally { test.Delete(true); }
            }
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
    }
var sample = Dxf.Open("Samples/Plate.dxf");
var review = new Review(sample, new(new() { ["CUT"] = Role.Cut, ["MARK"] = Role.Engrave }));
review.Apply(review.Prepare(null));
review.Apply(review.Prepare(review.Current.Check.Issues.Single()));
var output = Path.Combine(folder.FullName, "Plate_checked.dxf");
if (!File.Exists(output) && !File.Exists(Path.ChangeExtension(output, ".json"))) Reports.Export(review, output);
foreach (int count in new[] { 1500, 10000, 100000 })
{
    var data = new StringBuilder("0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\nAC1027\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n");
    for (int i = 0; i < count; i++)
        data.Append($"0\nCIRCLE\n8\nA\n10\n{i % 400 * 5}\n20\n{i / 400 * 5}\n40\n1\n");
    var bytes = Encoding.ASCII.GetBytes(data.Append("0\nENDSEC\n0\nEOF\n").ToString());
    var timer = Stopwatch.StartNew();
    var doc = Dxf.Parse(bytes);
    long read = timer.ElapsedMilliseconds;
    var result = new Review(doc, new(new()
    {
        ["A"] = Role.Cut
    }));
    timer.Stop();
    Console.WriteLine($"{count}: parse {read} ms, total {timer.ElapsedMilliseconds} ms, peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB");
    if (count == 1500 && (result.Current.Check.Metrics.Holes != 0 ||
        result.Current.Check.Metrics.CutAreaMm2 is not double area || Math.Abs(area - count * Math.PI) > 1e-6))
        throw new Exception("Incorrect circle nesting");
    if (result.Current.Check.Status != Status.Passed)
        throw new Exception("Unexpected failure");
}
