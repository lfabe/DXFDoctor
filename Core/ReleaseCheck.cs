using System.Text.Json;

namespace Doctor;

public sealed record ReleaseCheck(Version Latest)
{
    public static Version Installed { get; } = Version.Parse(typeof(ReleaseCheck).Assembly.GetName().Version!.ToString(3));
    public bool Available => Latest > Installed;
    public string Page => $"https://github.com/lfabe/DXFDoctor/releases/tag/v{Latest}";

    public static ReleaseCheck Parse(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.False &&
            root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.False &&
            root.TryGetProperty("tag_name", out var tag) && tag.ValueKind == JsonValueKind.String &&
            tag.GetString() is string name && name.StartsWith('v') && Version.TryParse(name[1..], out var v) &&
            v.Build >= 0 && v.Revision < 0 && name == $"v{v}")
            return new(v);
        throw new InvalidDataException("Не удалось распознать номер стабильного выпуска.");
    }

    public static async Task<ReleaseCheck> Fetch(CancellationToken ct)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1024 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"DXFDoctor/{Installed}");
        return Parse(await client.GetStringAsync("https://api.github.com/repos/lfabe/DXFDoctor/releases/latest", ct));
    }
}
