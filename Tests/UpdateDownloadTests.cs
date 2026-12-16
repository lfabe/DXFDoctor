using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Doctor;
using Xunit;

public class UpdateDownloadTests : IDisposable
{
    const string Releases = "https://api.github.com/repos/lfabe/DXFDoctor/releases/";
    const string Web = "https://github.com/lfabe/DXFDoctor/releases/";
    const string Msi = "DXFDoctor-9.2.3-win-x64.msi", Zip = "DXFDoctor-9.2.3-win-x64.zip";
    const string Cdn = "https://release-assets.githubusercontent.com/github-production-release-asset/1493163726/39cfc841-b4d2-476c-bcee-012cfb618db3?signature=test";
    static readonly byte[] Installer = "installer"u8.ToArray(), Portable = "zip"u8.ToArray();
    static readonly byte[] Sums = Encoding.ASCII.GetBytes($"{Hash(Portable)}  {Zip}\r\n{Hash(Installer)}  {Msi}\r\n");
    static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    readonly DirectoryInfo local = Directory.CreateTempSubdirectory();
    public void Dispose() => local.Delete(true);

    static string Metadata(byte[]? sums = null)
    {
        static object Asset(int id, string name, byte[] bytes) => new
        {
            id, name, state = "uploaded", size = bytes.Length, digest = "sha256:" + Hash(bytes),
            url = Releases + "assets/" + id, browser_download_url = Web + "download/v9.2.3/" + name
        };
        return JsonSerializer.Serialize(new
        {
            tag_name = "v9.2.3", draft = false, prerelease = false, html_url = Web + "tag/v9.2.3",
            assets = new[] { Asset(1, Msi, Installer), Asset(2, Zip, Portable), Asset(3, "SHA256SUMS.txt", sums ?? Sums) }
        });
    }

    sealed class Network(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Headers.Authorization);
            if (request.RequestUri!.AbsoluteUri.Contains("/assets/"))
                Assert.Contains(request.Headers.Accept, x => x.MediaType == "application/octet-stream");
            return Task.FromResult(respond(request.RequestUri.AbsoluteUri));
        }
    }
    static HttpResponseMessage Bytes(byte[] data) => new() { Content = new ByteArrayContent(data) };
    static HttpResponseMessage Redirect(string uri) => new(HttpStatusCode.Found) { Headers = { Location = new Uri(uri) } };
    static Task<ReleaseCheck> Fetch(string metadata) => ReleaseCheck.Fetch(new Network(url =>
    {
        Assert.Equal(Releases + "latest", url);
        return new() { Content = new StringContent(metadata, Encoding.UTF8, "application/json") };
    }), default);

    [Fact]
    public void DuplicateReleasePropertiesCannotHideDraft()
    {
        Assert.Throws<JsonException>(() => ReleaseCheck.Parse(
            """{"tag_name":"v9.2.3","draft":true,"draft":false,"prerelease":false}"""));
    }

    [Theory]
    [InlineData(UpdateKind.Msi)]
    [InlineData(UpdateKind.Portable)]
    public async Task StagesOnlySelectedVerifiedPackageAndCleansUp(UpdateKind kind)
    {
        var release = await Fetch(Metadata());
        Assert.True(release.CanDownload(kind));
        Assert.False(release.CanDownload((UpdateKind)99));
        var expected = kind == UpdateKind.Msi ? Installer : Portable;
        var request = Releases + (kind == UpdateKind.Msi ? "assets/1" : "assets/2");
        var handler = new Network(url => url switch
        {
            Releases + "assets/3" => Bytes(Sums),
            _ when url == request => Redirect(Cdn),
            Cdn => Bytes(expected),
            _ => throw new InvalidOperationException(url)
        });
        using var staged = await release.DownloadAsync(kind, null, default, handler, local.FullName);
        Assert.Equal(new Version(9, 2, 3), staged.Version);
        Assert.Equal(kind, staged.Kind);
        Assert.Equal(Hash(expected), staged.Sha256);
        Assert.Equal(expected, File.ReadAllBytes(staged.FilePath));
        Assert.Equal(kind == UpdateKind.Msi ? Msi : Zip, Path.GetFileName(staged.FilePath));
        var folder = Directory.GetParent(staged.FilePath)!;
        Assert.Equal(Path.Combine(local.FullName, "DXFDoctor", "Updates"), folder.Parent!.FullName);
        Assert.True(Guid.TryParseExact(folder.Name, "N", out _));
        staged.Dispose();
        Assert.False(Directory.Exists(folder.FullName));
    }

    [Fact]
    public async Task CleanupIsLimitedToTheOwnedFileEvenIfStageIsReused()
    {
        var release = await Fetch(Metadata());
        var handler = new Network(url => Bytes(url == Releases + "assets/3" ? Sums : Installer));
        using var staged = await release.DownloadAsync(UpdateKind.Msi, null, default, handler, local.FullName);
        var sentinel = Path.Combine(Path.GetDirectoryName(staged.FilePath)!, "unrelated.txt");
        File.WriteAllText(sentinel, "keep");
        staged.Dispose();
        Assert.False(File.Exists(staged.FilePath));
        Assert.Equal("keep", File.ReadAllText(sentinel));
        File.WriteAllText(staged.FilePath, "new owner");
        staged.Dispose();
        Assert.Equal("new owner", File.ReadAllText(staged.FilePath));
    }

    [Fact]
    public async Task VersionOnlyParseAndOlderReleaseCannotStartDownloads()
    {
        var untrusted = ReleaseCheck.Parse(Metadata());
        Assert.False(untrusted.CanDownload(UpdateKind.Msi));
        var older = await Fetch(Metadata().Replace("9.2.3", "0.0.1"));
        Assert.False(older.CanDownload(UpdateKind.Portable));
        await Assert.ThrowsAsync<InvalidDataException>(() => untrusted.DownloadAsync(
            UpdateKind.Msi, null, default, new Network(_ => throw new InvalidOperationException()), local.FullName));
    }

    [Theory]
    [InlineData("/lfabe/", "/impostor/")]
    [InlineData("download/v9.2.3/", "download/v9.2.4/")]
    [InlineData("assets/1", "assets/2")]
    [InlineData("uploaded", "starter")]
    [InlineData("sha256:", "sha1:")]
    [InlineData("SHA256SUMS.txt", "sums.txt")]
    [InlineData(Zip, Msi)]
    [InlineData("\"size\":9", "\"size\":9999999999")]
    public async Task RejectsWrongRepositoryVersionAssetOrDigest(string before, string after)
    {
        var body = Metadata().Replace(before, after);
        await Assert.ThrowsAsync<InvalidDataException>(() => Fetch(body));
    }

    [Theory]
    [InlineData("http://release-assets.githubusercontent.com/image")]
    [InlineData("https://release-assets.githubusercontent.com.attacker.invalid/image")]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/1/39cfc841-b4d2-476c-bcee-012cfb618db3")]
    [InlineData("https://github.com/lfabe/DXFDoctor/releases/")]
    [InlineData(Cdn)] // A second hop, even to the same CDN, is forbidden.
    public async Task CannotFollowArbitraryOrRepeatedRedirects(string redirect)
    {
        var release = await Fetch(Metadata());
        var calls = 0;
        var handler = new Network(_ => ++calls <= 2 ? Redirect(redirect) : throw new InvalidOperationException());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            release.DownloadAsync(UpdateKind.Portable, null, default, handler, local.FullName));
        Assert.Equal(redirect == Cdn ? 2 : 1, calls);
    }

    [Theory]
    [InlineData("wrong checksum file")]
    [InlineData("valid checksum file for different package")]
    [InlineData("same size, changed bytes")]
    [InlineData("too short")]
    [InlineData("too long")]
    [InlineData("unknown length overrun")]
    public async Task MismatchLeavesNoUsableOrPartialPackage(string error)
    {
        var forged = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(Sums).Replace(Hash(Portable), Hash(Installer)));
        var sums = error == "valid checksum file for different package" ? forged : Sums;
        var release = await Fetch(Metadata(sums));
        var handler = new Network(url =>
        {
            if (url == Releases + "assets/3") return Bytes(error == "wrong checksum file" ? forged : sums);
            var response = Bytes(error switch
            {
                "same size, changed bytes" => "bad"u8.ToArray(),
                "too short" => "zi"u8.ToArray(),
                "too long" or "unknown length overrun" => "zipp"u8.ToArray(),
                _ => throw new InvalidOperationException("Unverified manifest must stop the package request.")
            });
            if (error == "unknown length overrun") response.Content.Headers.ContentLength = null;
            return response;
        });
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            release.DownloadAsync(UpdateKind.Portable, null, default, handler, local.FullName));
        Assert.Empty(local.GetFiles("*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CancellationDuringDownloadRemovesStage()
    {
        var release = await Fetch(Metadata());
        using var stop = new CancellationTokenSource();
        var handler = new Network(url =>
        {
            if (url == Releases + "assets/3") return Bytes(Sums);
            stop.Cancel();
            return Bytes(Installer);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            release.DownloadAsync(UpdateKind.Msi, null, stop.Token, handler, local.FullName));
        Assert.Empty(local.GetFiles("*", SearchOption.AllDirectories));
    }
}
