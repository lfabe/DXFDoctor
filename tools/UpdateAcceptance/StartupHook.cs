using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Desktop;
using Doctor;

// Loaded in one packaged DXFDoctor.exe on an ephemeral Windows runner only.
// Drive the real downloader and handoff before the WPF event loop. No test
// command, alternate install root or URL override ships in the application.
public static class StartupHook
{
    public static void Initialize()
    {
        Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS", null);
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted"
            || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("This test is restricted to a disposable runner.");

        string Take(string key)
        {
            var value = Environment.GetEnvironmentVariable(key) ?? throw new InvalidOperationException(key);
            Environment.SetEnvironmentVariable(key, null);
            return value;
        }

        var receipt = Take("DXF_TEST_RECEIPT");
        try
        {
            var result = Run(Take("DXF_TEST_FIXTURE"), Take("DXF_TEST_CASE")).GetAwaiter().GetResult();
            File.WriteAllText(receipt, JsonSerializer.Serialize(result));
            Environment.Exit(0); // The helper must wait for this exact parent to exit.
        }
        catch (Exception ex)
        {
            File.WriteAllText(receipt, ex.ToString());
            Environment.Exit(1);
        }
    }

    static async Task<object> Run(string fixture, string scenario)
    {
        var msi = scenario == "msi";
        if (UpdateInstaller.IsMsiInstallation() != msi)
            throw new InvalidOperationException($"Installation misidentified: {AppContext.BaseDirectory}");

        var kind = msi ? UpdateKind.Msi : UpdateKind.Portable;
        var current = ReleaseCheck.Installed;
        var next = new Version(current.Major, current.Minor, current.Build + 1);
        var release = await ReleaseCheck.Fetch(new LocalRelease(fixture, next), CancellationToken.None);
        if (release.Latest != next || !release.CanDownload(kind)) throw new Exception("Missing update");
        var staged = await release.DownloadAsync(kind, null, CancellationToken.None, new LocalRelease(fixture, next),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var package = staged.FilePath;
        var destination = AppContext.BaseDirectory;
        var refused = false;
        try
        {
            if (scenario == "tamper")
            {
                // Keep the file name and length valid. The trust boundary must
                // detect a modified file even after DownloadAsync succeeded.
                using var stream = File.Open(package, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                stream.Position = 10; // ZIP local-header timestamp; payloads and CRCs remain readable.
                int timestamp = stream.ReadByte();
                stream.Position = 10;
                stream.WriteByte((byte)(timestamp ^ 1));
            }

            try
            {
                var other = await UpdateInstaller.StartAsync(staged.Version, package, staged.Sha256,
                    new CancellationToken(scenario == "cancel"));
                if (scenario is "cancel" or "tamper" || (scenario == "side") != (other != null))
                    throw new InvalidOperationException($"Unexpected handoff for {scenario}: {other}");
                if (other != null) destination = other;
            }
            catch (OperationCanceledException) when (scenario == "cancel") { refused = true; }
            catch (InvalidDataException) when (scenario == "tamper") { refused = true; }
            return new { current, next, package, destination, refused };
        }
        finally
        {
            if (refused) staged.Dispose(); // On success ownership passes to the real helper.
        }
    }

    // Only the remote server is substituted. The bytes are from actual local
    // WiX/ZIP builds, and the installer is NOT run from this HTTP fixture.
    sealed class LocalRelease(string folder, Version version) : HttpMessageHandler
    {
        const string Api = "https://api.github.com/repos/lfabe/DXFDoctor/releases";
        const string Web = "https://github.com/lfabe/DXFDoctor/releases";
        readonly string[] names =
            [$"DXFDoctor-{version}-win-x64.msi", $"DXFDoctor-{version}-win-x64.zip", "SHA256SUMS.txt"];

        object Asset(string name, int index)
        {
            int id = 101 + index;
            using var data = File.OpenRead(Path.Combine(folder, name));
            return new
            {
                id, name, state = "uploaded", size = data.Length,
                digest = $"sha256:{Convert.ToHexStringLower(SHA256.HashData(data))}",
                url = $"{Api}/assets/{id}",
                browser_download_url = $"{Web}/download/v{version}/{name}"
            };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string? url = request.RequestUri?.AbsoluteUri;
            HttpContent body;
            if (url == $"{Api}/latest")
                body = new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name = $"v{version}", html_url = $"{Web}/tag/v{version}",
                    draft = false, prerelease = false, assets = names.Select(Asset)
                }), System.Text.Encoding.UTF8, "application/json");
            else
            {
                int index = Enumerable.Range(0, names.Length).FirstOrDefault(i => url == $"{Api}/assets/{101 + i}", -1);
                if (index < 0) throw new HttpRequestException($"Unexpected request: {url}");
                body = new StreamContent(File.OpenRead(Path.Combine(folder, names[index])));
                body.Headers.ContentType = new("application/octet-stream");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = body, RequestMessage = request });
        }
    }
}
