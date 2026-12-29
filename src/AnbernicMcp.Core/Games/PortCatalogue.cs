using System.Text;
using System.Text.Json;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Games;

public sealed record CataloguePort(string Name, string Title, IReadOnlyList<string> Items, string? Runtime);

public sealed record PortList(string Source, DateTimeOffset AsOf, IReadOnlyList<CataloguePort> Ports);

/// <summary>PortMaster's list of ports: the copy on the card, or else the current one from GitHub.</summary>
public sealed class PortCatalogue(HttpMessageHandler? internet = null)
{
    private const string GitHubList =
        "https://github.com/PortsMaster/PortMaster-New/releases/latest/download/ports.json";

    private static readonly TimeSpan GitHubTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _internet = new(internet ?? new SocketsHttpHandler(), disposeHandler: internet is null)
    {
        Timeout = GitHubTimeout,
    };

    public async Task<PortList> GetAsync(ICardReader reader, CancellationToken ct) =>
        await FromCardAsync(reader, ".cache.json", ct)
        ?? await FromCardAsync(reader, ".source.json", ct)
        ?? await FromGitHubAsync(ct);

    public static IReadOnlyList<CataloguePort> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        // source.json keeps the list under data.info, the cache under info, and ports.json under ports.
        var ports = Object(root, "data") is { } data && Object(data, "info") is { } nested ? nested
            : Object(root, "info") ?? Object(root, "ports");
        if (ports is not { } list) return [];

        return
        [
            .. list.EnumerateObject()
                .Where(port => port.Value.ValueKind == JsonValueKind.Object)
                .Select(port =>
                {
                    var attributes = Object(port.Value, "attr");
                    return new CataloguePort(
                        port.Name,
                        attributes is { } a && a.TryGetProperty("title", out var title)
                        && title.ValueKind == JsonValueKind.String ? title.GetString()! : port.Name,
                        port.Value.TryGetProperty("items", out var items) ? Strings(items) : [],
                        attributes is { } b && b.TryGetProperty("runtime", out var runtime)
                        && string.Join(", ", Strings(runtime)) is { Length: > 0 } names ? names : null);
                }),
        ];
    }

    private static async Task<PortList?> FromCardAsync(ICardReader reader, string suffix, CancellationToken ct)
    {
        var folder = DevicePath.Of("mmc", "MUOS/PortMaster/config");
        if (await reader.BrowseAsync(folder, ct) is not { } listing) return null;

        var ports = new Dictionary<string, CataloguePort>();
        DateTimeOffset? asOf = null;
        foreach (var file in listing.Items
                     .Where(item => !item.IsDirectory && item.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(item => item.Modified))
        {
            var content = new MemoryStream();
            await reader.DownloadAsync(folder.Combine(file.Name), content, ct);
            try
            {
                foreach (var port in Parse(Encoding.UTF8.GetString(content.ToArray()).TrimStart('\uFEFF')))
                    ports.TryAdd(port.Name, port);
                asOf ??= file.Modified;
            }
            catch (JsonException)
            {
                // A half-written cache is skipped; another file or GitHub serves.
            }
        }

        return ports.Count == 0 ? null : new PortList("PortMaster's list on the card", asOf!.Value, [.. ports.Values]);
    }

    private async Task<PortList> FromGitHubAsync(CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, GitHubList);
            request.Headers.UserAgent.ParseAdd("anbernic-mcp");
            using var response = await _internet.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var ports = Parse(await response.Content.ReadAsStringAsync(ct));
            return new PortList("PortMaster's current list from GitHub", DateTimeOffset.UtcNow, ports);
        }
        catch (Exception e) when (!ct.IsCancellationRequested &&
                                  e is HttpRequestException or JsonException or OperationCanceledException)
        {
            throw new AnbernicException(ErrorKind.Unavailable,
                "The card has no PortMaster list and it could not be fetched from GitHub.", e);
        }
    }

    private static JsonElement? Object(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.Object ? value : null;

    /// <summary>A string or an array of strings.</summary>
    private static IReadOnlyList<string> Strings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Array =>
            [.. element.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)],
        _ => [],
    };
}
