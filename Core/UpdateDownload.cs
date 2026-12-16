using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

[assembly: InternalsVisibleTo("Tests")]
[assembly: InternalsVisibleTo("Smoke")]
[assembly: InternalsVisibleTo("UpdateAcceptance")]

namespace Doctor;

public enum UpdateKind { Msi, Portable }

public sealed class StagedUpdate : IDisposable
{
    public string FilePath { get; }
    public string Sha256 { get; }
    public Version Version { get; }
    public UpdateKind Kind { get; }

    internal StagedUpdate(string filePath, string sha256, Version version, UpdateKind kind) =>
        (FilePath, Sha256, Version, Kind) = (filePath, sha256, version, kind);

    // Ownership passes to the installer only after successful handoff.
    int disposed;
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) Remove(FilePath);
    }

    internal static void Remove(string path, bool ownsFile = true)
    {
        try
        {
            if (ownsFile) File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!); // Never recurse into somebody else's files.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public sealed partial class ReleaseCheck
{
    public Task<StagedUpdate> DownloadAsync(UpdateKind kind, IProgress<int>? progress, CancellationToken ct) =>
        DownloadAsync(kind, progress, ct, GitHub(), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal async Task<StagedUpdate> DownloadAsync(UpdateKind kind, IProgress<int>? progress, CancellationToken ct,
        HttpMessageHandler handler, string localAppData)
    {
        using var client = Client(handler);
        client.Timeout = TimeSpan.FromSeconds(90); // Large release assets can take longer to return headers.
        client.DefaultRequestHeaders.Accept.ParseAdd("application/octet-stream");
        if (!CanDownload(kind)) throw new InvalidDataException("Нет проверенного выпуска для обновления.");
        var package = assets[FileName(kind)];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var token = timeout.Token;
        token.ThrowIfCancellationRequested();
        progress?.Report(0);

        // GitHub's digest pins each asset at check time. The published manifest must agree for both packages.
        using var sums = new MemoryStream();
        await CopyVerified(client, assets[Sums], sums, null, token).ConfigureAwait(false);
        var lines = Encoding.ASCII.GetString(sums.ToArray()).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        if (lines.Length != 2 || assets.Values.Any(a => a.Name != Sums && !lines.Contains($"{a.Sha256}  {a.Name}")))
            throw new InvalidDataException("SHA256SUMS.txt не совпадает с данными выпуска на GitHub.");

        token.ThrowIfCancellationRequested();
        var target = Path.Combine(CreateStage(localAppData), package.Name);
        var partial = target + ".partial";
        var ownsFile = false;
        try
        {
            var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
            ownsFile = true;
            await using (file.ConfigureAwait(false))
                await CopyVerified(client, package, file, progress, token).ConfigureAwait(false);
            progress?.Report(100);
            token.ThrowIfCancellationRequested();
            File.Move(partial, target);
            return new StagedUpdate(target, package.Sha256, Latest, kind);
        }
        catch
        {
            StagedUpdate.Remove(partial, ownsFile);
            throw;
        }
    }

    static string CreateStage(string root)
    {
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root))
            throw new IOException("Недоступна локальная папка пользователя.");
        static DirectoryInfo Check(DirectoryInfo folder) => folder.Attributes.HasFlag(FileAttributes.ReparsePoint)
            ? throw new IOException("Нельзя загрузить обновление через ссылку на папку.") : folder;
        var directory = Check(new DirectoryInfo(root));
        foreach (var name in new[] { "DXFDoctor", "Updates", Guid.NewGuid().ToString("N") })
            directory = Check(directory.CreateSubdirectory(name));
        return directory.FullName;
    }

    static Uri ReleaseAssetLocation(Uri? uri)
    {
        // One signed CDN hop only, scoped to the numeric GitHub repository ID for lfabe/DXFDoctor.
        const string prefix = "https://release-assets.githubusercontent.com/github-production-release-asset/1493163726/";
        if (uri is { IsAbsoluteUri: true } && uri.Fragment == "" && uri.Query.Length > 1 &&
            uri.OriginalString.StartsWith(prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(uri.OriginalString.AsSpan(prefix.Length, uri.OriginalString.IndexOf('?') - prefix.Length),
                "D", out _)) return uri;
        throw new InvalidDataException("Недопустимое перенаправление при загрузке выпуска.");
    }

    static async Task CopyVerified(HttpClient client, Asset asset, Stream output, IProgress<int>? progress, CancellationToken ct)
    {
        const HttpCompletionOption headers = HttpCompletionOption.ResponseHeadersRead;
        using var first = await client.GetAsync(asset.Url, headers, ct).ConfigureAwait(false);
        using var redirected = first.StatusCode == HttpStatusCode.Found
            ? await client.GetAsync(ReleaseAssetLocation(first.Headers.Location), headers, ct).ConfigureAwait(false)
            : null;
        var response = redirected ?? first;
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentLength is long size && size != asset.Size)
            throw new InvalidDataException("GitHub не вернул файл выпуска ожидаемого размера.");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[65536];
        long total = 0;
        int last = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += count;
            if (total > asset.Size) throw new InvalidDataException("Размер загружаемого файла превышает заявленный.");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            int percent = (int)(99 * total / asset.Size);
            if (percent > last) progress?.Report(last = percent);
        }
        if (total != asset.Size || Convert.ToHexStringLower(hash.GetHashAndReset()) != asset.Sha256)
            throw new InvalidDataException($"Размер или SHA-256 файла {asset.Name} не совпадает с данными выпуска.");
    }
}
