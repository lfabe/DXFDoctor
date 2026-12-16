using System.Net;
using System.Text.Json;

namespace Doctor;

public sealed partial class ReleaseCheck(Version latest)
{
    const string Api = "https://api.github.com/repos/lfabe/DXFDoctor/releases/";
    const string Web = "https://github.com/lfabe/DXFDoctor/releases/";
    const string Sums = "SHA256SUMS.txt";
    sealed record Asset(string Name, string Url, long Size, string Sha256);
    readonly Dictionary<string, Asset> assets = new(StringComparer.Ordinal);

    public Version Latest { get; } = latest;
    public static Version Installed { get; } = Version.Parse(typeof(ReleaseCheck).Assembly.GetName().Version!.ToString(3));
    public bool Available => Latest > Installed;
    public string Page => $"{Web}tag/v{Latest}";

    // Parsing caller-supplied JSON never grants permission to download a package.
    public static ReleaseCheck Parse(string body) => Parse(body, fromGitHub: false);

    static ReleaseCheck Parse(string body, bool fromGitHub)
    {
        using var doc = JsonDocument.Parse(body, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.False &&
            root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.False &&
            root.TryGetProperty("tag_name", out var tag) && tag.ValueKind == JsonValueKind.String &&
            tag.GetString() is string name && name.StartsWith('v') && Version.TryParse(name[1..], out var v) &&
            v.Build >= 0 && v.Revision < 0 && name == $"v{v}")
        {
            var release = new ReleaseCheck(v);
            if (fromGitHub && release.Available) release.ReadAssets(root);
            return release;
        }
        throw new InvalidDataException("Не удалось распознать номер стабильного выпуска.");
    }

    string FileName(UpdateKind kind) => kind switch
    {
        UpdateKind.Msi => $"DXFDoctor-{Latest}-win-x64.msi",
        UpdateKind.Portable => $"DXFDoctor-{Latest}-win-x64.zip",
        _ => ""
    };

    public bool CanDownload(UpdateKind kind) => Available && assets.ContainsKey(FileName(kind));

    void ReadAssets(JsonElement root)
    {
        static string? Text(JsonElement obj, string key) =>
            obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        static long Number(JsonElement obj, string key) =>
            obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out var n) ? n : 0;

        const string invalid = "Состав или контрольные суммы выпуска не подтверждены. Обновление отменено.";
        if (Text(root, "html_url") != Page || !root.TryGetProperty("assets", out var list) ||
            list.ValueKind != JsonValueKind.Array) throw new InvalidDataException(invalid);

        var ids = new HashSet<long>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) throw new InvalidDataException(invalid);
            var name = Text(item, "name");
            if (name == null || name != Sums && name != FileName(UpdateKind.Msi) && name != FileName(UpdateKind.Portable)) continue;
            var id = Number(item, "id");
            var url = $"{Api}assets/{id}";
            var size = Number(item, "size");
            var digest = Text(item, "digest");
            if (id <= 0 || !ids.Add(id) || Text(item, "state") != "uploaded" || Text(item, "url") != url ||
                Text(item, "browser_download_url") != $"{Web}download/v{Latest}/{name}" ||
                size <= 0 || size > (name == Sums ? 4096 : 256 * 1024 * 1024) ||
                digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                !digest[7..].All(Uri.IsHexDigit) || !assets.TryAdd(name, new(name, url, size, digest[7..].ToLowerInvariant())))
                throw new InvalidDataException(invalid);
        }
        if (assets.Count != 3) throw new InvalidDataException(invalid);
    }

    static HttpClientHandler GitHub() => new() { AllowAutoRedirect = false, UseCookies = false };
    static HttpClient Client(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1024 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"DXFDoctor/{Installed}");
        return client;
    }

    public static Task<ReleaseCheck> Fetch(CancellationToken ct) => Fetch(GitHub(), ct);

    internal static async Task<ReleaseCheck> Fetch(HttpMessageHandler handler, CancellationToken ct)
    {
        using var client = Client(handler);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.GetAsync(Api + "latest", ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("GitHub не вернул описание выпуска.");
        return Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), fromGitHub: true);
    }
}
