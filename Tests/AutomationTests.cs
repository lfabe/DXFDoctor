using System.Text.Json;
using Doctor;
using Xunit;

public class AutomationTests : IDisposable
{
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    string FileAt(string name) => Path.Combine(folder.FullName, name);
    const string Circle = "0 CIRCLE 8 0 10 0 20 0 40 50 ";
    void Draw(string name, string body) => File.WriteAllText(FileAt(name),
        ("0 SECTION 2 HEADER 9 $ACADVER 1 AC1009 9 $INSUNITS 70 4 0 ENDSEC 0 SECTION 2 ENTITIES " +
        body + "0 ENDSEC 0 EOF").Replace(' ', '\n'));

    [Fact]
    public void UnconfirmedLayerAndMissingSpaceNeverExport()
    {
        Draw("a.dxf",Circle);
        string[] args = [folder.FullName,"--out",FileAt("report"),"--export"];
        Assert.Equal(1,Options.Parse(args).Run(default));
        Assert.Empty(Directory.GetFiles(FileAt("report"),"*.dxf",SearchOption.AllDirectories));
        Assert.Throws<IOException>(() => Options.Parse(args));
        Assert.Throws<IOException>(() => Options.Parse([folder.FullName,"--out",folder.FullName]));
        Assert.Throws<ArgumentException>(() => Options.Parse([folder.FullName,"--out",FileAt("a"),"--height","5"]));
        args[2] = FileAt("large");
        Assert.Equal(1,Options.Parse([.. args,"--cut","0","--mark","AA","--height","100"]).Run(default));
        Assert.Empty(Directory.GetFiles(FileAt("large"),"*.dxf",SearchOption.AllDirectories));
    }

    [Fact]
    public void ExportIsExplicitAndErrorsDoNotBlockOtherFiles()
    {
        Draw("А.dxf",Circle+Circle);
        var original = Dxf.Open(FileAt("А.dxf"));
        string[] args = [folder.FullName,"--out",FileAt("first"),"--cut","0","--clean","--mark","Д-{n}","--height","3,5"];
        Assert.Equal(0,Options.Parse(args).Run(default));
        Assert.Empty(Directory.GetFiles(FileAt("first"),"*.dxf",SearchOption.AllDirectories));
        File.WriteAllText(FileAt("broken.dxf"),"broken");
        args[2] = FileAt("second");
        Assert.Equal(1,Options.Parse([.. args,"--export"]).Run(default));
        Assert.True(File.Exists(FileAt("second/summary.xlsx")));
        using var json = JsonDocument.Parse(File.ReadAllBytes(FileAt("second/summary.json")));
        Assert.Equal(1,json.RootElement.GetProperty("Skipped").GetInt32());
        Assert.Equal(1,json.RootElement.GetProperty("Exported").GetInt32());
        var copy = Dxf.Open(Assert.Single(Directory.GetFiles(FileAt("second/DXF"),"*.dxf")));
        Assert.Single(copy.Original,e => e.Layer == "0");
        Assert.Contains(copy.Original,e => e.Layer == Marking.Layer);
        Dxf.VerifySource(original);
    }

    [Fact]
    public async Task WatchProcessesStableFilesOnceAndContinuesNumbering()
    {
        Draw("A.dxf",Circle);
        var opts = Options.Parse([folder.FullName,"--out",FileAt("queue"),"--cut","0","--mark","{n}","--watch"]);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var run = Task.Run(() => opts.Run(stop.Token));
        try
        {
            async Task<string?> Read(string id)
            {
                string path = FileAt($"queue/{id}/summary");
                while (!File.Exists(path + ".xlsx") && !run.IsCompleted) await Task.Delay(100,stop.Token);
                using var json = JsonDocument.Parse(File.ReadAllBytes(path + ".json"));
                return json.RootElement.GetProperty("Results")[0].GetProperty("Changes")[0].GetProperty("Mark").GetProperty("Text").GetString();
            }
            Assert.Equal("001",await Read("00001"));
            Draw("B.dxf",Circle);
            Assert.Equal("002",await Read("00002"));
            Assert.Equal(2,Directory.GetDirectories(FileAt("queue")).Length);
        }
        finally
        {
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await run);
        }
    }

    [Fact]
    public void MonitoringCancelsBeforeWritingResults()
    {
        Draw("A.dxf",Circle);
        var opts = Options.Parse([folder.FullName,"--out",FileAt("watch"),"--cut","0","--watch"]);
        Assert.Throws<OperationCanceledException>(() => opts.Run(new(true)));
        Assert.Empty(Directory.GetFiles(FileAt("watch"),"*",SearchOption.AllDirectories));
    }

    public void Dispose() => folder.Delete(true);
}
