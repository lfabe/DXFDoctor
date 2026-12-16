using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Doctor;
using Xunit;

public sealed class UpdateFilesTests : IDisposable
{
    readonly string temp = Directory.CreateTempSubdirectory("DXF Doctor тест ").FullName;
    public void Dispose() => Directory.Delete(temp, true);

    static readonly Dictionary<string, string> Published = new()
    {
        ["DXFDoctor.exe"] = "desktop",
        ["DXFDoctor.dll"] = "window",
        ["Core.dll"] = "core",
        ["DXFDoctor.runtimeconfig.json"] = "runtime",
        ["DXFDoctor.deps.json"] = "deps",
        ["DXFDoctor.Cli.exe"] = "cli",
        ["Plate.dxf"] = "sample",
        ["ru/Help.resources.dll"] = "помощь"
    };
    static string Hash(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    static string List() => string.Join("\r\n", Published.Select(p => $"{Hash(p.Value)}  {p.Key}")) + "\r\n";
    string PathTo(string file) => Path.Combine(temp, file);

    string Installed()
    {
        string root = PathTo("Программа");
        Directory.CreateDirectory(Path.Combine(root, "ru"));
        foreach (var p in Published)
            File.WriteAllText(Path.Combine(root, p.Key), p.Value);
        File.WriteAllText(Path.Combine(root, "DXFDoctor.payload"), List());
        return root;
    }

    MemoryStream Zip(string? extra = null, string? skip = null, string? replaced = null)
    {
        MemoryStream buffer = new();
        using (ZipArchive zip = new(buffer, ZipArchiveMode.Create, true))
        {
            foreach (var p in Published)
                if (p.Key != skip)
                    zip.CreateEntry("DXFDoctor/" + p.Key).Open().WriteAndClose(p.Key == replaced ? "unexpected" : p.Value);
            zip.CreateEntry("DXFDoctor/DXFDoctor.payload").Open().WriteAndClose(List());
            if (extra != null)
                zip.CreateEntry(extra).Open().WriteAndClose("extra");
        }
        buffer.Position = 0;
        return buffer;
    }

    [Fact]
    public void PackageMustMatchOriginalHashAndIsRewoundBeforeUse()
    {
        var path = PathTo("package.zip");
        File.WriteAllText(path, "good package");
        string digest = Hash("good package");
        using (var package = UpdateFiles.OpenVerified(path, digest.ToUpperInvariant()))
        using (StreamReader reader = new(package))
            Assert.Equal("good package", reader.ReadToEnd());
        File.WriteAllText(path, "fake package");
        Assert.Throws<InvalidDataException>(() => UpdateFiles.OpenVerified(path, digest));
        Assert.Throws<InvalidDataException>(() => UpdateFiles.OpenVerified(path, "invalid"));
        File.Delete(path);
    }

    [Fact]
    public void VerifiedArchiveCanReplaceOnlyUntouchedPortableFolder()
    {
        var root = Installed();
        var next = Directory.CreateDirectory(PathTo("next")).FullName;
        using var zip = Zip();
        var files = UpdateFiles.Extract(zip, next);
        Assert.Equal("помощь", File.ReadAllText(Path.Combine(next, "ru", "Help.resources.dll")));
        Assert.True(files.IsClean(root));
        File.WriteAllText(Path.Combine(root, "Plate.dxf"), "personal");
        Assert.False(files.IsClean(root));
        File.WriteAllText(Path.Combine(root, "Plate.dxf"), "sample");
        string extra = Path.Combine(root, "old.dll");
        File.WriteAllText(extra, "not a published file");
        Assert.False(files.IsClean(root));
        File.Delete(extra);
        Directory.CreateDirectory(Path.Combine(root, "Мои чертежи"));
        Assert.False(files.IsClean(root));
    }

    [Theory]
    [InlineData("DXFDoctor/../../escape")]
    [InlineData("DXFDoctor/..\\escape")]
    [InlineData("DXFDoctor/foo:stream")]
    [InlineData("DXFDoctor/foo./app.exe")]
    [InlineData("DXFDoctor/COM1.dll")]
    [InlineData("DXFDoctor/AUX")]
    [InlineData("DXFDoctor/C:/app.exe")]
    [InlineData("DXFDoctor/a/b/c")]
    [InlineData("DXFDoctor/a//b")]
    [InlineData("DXFDoctor/CORE.dll")]
    [InlineData("DXFDoctor/UNKNOWN.DLL")]
    [InlineData("DXFDoctor/Core.dll")]
    [InlineData("DXFDoctor/DXFDoctor.payload ")]
    [InlineData("Other/DXFDoctor.exe")]
    public void NoTraversalWindowsAliasesDuplicateOrUnlistedFiles(string extra)
    {
        using var zip = Zip(extra);
        string destination = Directory.CreateDirectory(PathTo("next")).FullName;
        Assert.Throws<InvalidDataException>(() => UpdateFiles.Extract(zip, destination));
        Assert.False(File.Exists(PathTo("escape")));
    }

    [Fact]
    public void IncompleteOrCorruptZipDoesNotBecomeRunnable()
    {
        string next = Directory.CreateDirectory(PathTo("next")).FullName;
        using var incomplete = Zip(skip: "DXFDoctor.exe");
        Assert.Throws<InvalidDataException>(() => UpdateFiles.Extract(incomplete, next));
        string other = Directory.CreateDirectory(PathTo("other")).FullName;
        using var corrupt = Zip(replaced: "Core.dll");
        Assert.Throws<InvalidDataException>(() => UpdateFiles.Extract(corrupt, other));
    }

    [Fact]
    public void HelperNeverCopiesUnlistedFilesOrEditedSampleAndRefusesChangedBinary()
    {
        var root = Installed();
        File.WriteAllText(Path.Combine(root, "private.dxf"), "mine");
        File.WriteAllText(Path.Combine(root, "Plate.dxf"), "changed");
        File.WriteAllText(Path.Combine(root, "stray.dll"), "not part of release");
        var files = UpdateFiles.Read(root);
        string helper = Directory.CreateDirectory(PathTo("helper")).FullName;
        files.CopyRuntime(root, helper, default);
        Assert.Equal("desktop", File.ReadAllText(Path.Combine(helper, "DXFDoctor.exe")));
        Assert.False(File.Exists(Path.Combine(helper, "private.dxf")));
        Assert.False(File.Exists(Path.Combine(helper, "Plate.dxf")));
        Assert.False(File.Exists(Path.Combine(helper, "stray.dll")));
        File.WriteAllText(Path.Combine(root, "Core.dll"), "tampered");
        string second = Directory.CreateDirectory(PathTo("helper2")).FullName;
        Assert.Throws<InvalidDataException>(() => files.CopyRuntime(root, second, default));
    }

    [Fact]
    public void CleanupKeepsForeignFilesAndChangedRuntime()
    {
        var root = Installed();
        var files = UpdateFiles.Read(root);
        File.WriteAllText(Path.Combine(root, "personal.dxf"), "personal");
        File.WriteAllText(Path.Combine(root, "Core.dll"), "different");
        files.RemoveOwnedFiles(root);
        Assert.Equal("personal", File.ReadAllText(Path.Combine(root, "personal.dxf")));
        Assert.Equal("different", File.ReadAllText(Path.Combine(root, "Core.dll")));
        Assert.False(File.Exists(Path.Combine(root, "DXFDoctor.exe")));
    }

    [Fact]
    public void StagingCannotClaimAnExistingFolderEvenIfSomeBytesMatchThePackage()
    {
        var occupied = Installed();
        using var zip = Zip();
        Assert.Throws<IOException>(() => UpdateFiles.Extract(zip, occupied));
        Assert.Equal("desktop", File.ReadAllText(Path.Combine(occupied, "DXFDoctor.exe")));
        Assert.Equal("sample", File.ReadAllText(Path.Combine(occupied, "Plate.dxf")));
    }

    [Fact]
    public void LaunchFailureRollsBackCleanFolderAndLeavesNewFilesApart()
    {
        string root = Installed();
        string next = Directory.CreateDirectory(PathTo("next")).FullName;
        File.WriteAllText(Path.Combine(next, "DXFDoctor.exe"), "next");
        string backup = PathTo("old");
        Assert.Throws<IOException>(() => UpdateFiles.Swap(root, next, backup, () =>
        {
            Assert.Equal("next", File.ReadAllText(Path.Combine(root, "DXFDoctor.exe")));
            throw new IOException("start refused");
        }));
        Assert.Equal("desktop", File.ReadAllText(Path.Combine(root, "DXFDoctor.exe")));
        Assert.Equal("next", File.ReadAllText(Path.Combine(next, "DXFDoctor.exe")));
        Assert.False(Directory.Exists(backup));
        UpdateFiles.Swap(root, next, backup, () => { });
        Assert.Equal("desktop", File.ReadAllText(Path.Combine(backup, "DXFDoctor.exe")));
        Assert.Equal("next", File.ReadAllText(Path.Combine(root, "DXFDoctor.exe")));
    }
}

static class ZipFixtureExtensions
{
    internal static void WriteAndClose(this Stream stream, string text)
    {
        using (stream) stream.Write(Encoding.UTF8.GetBytes(text));
    }
}
