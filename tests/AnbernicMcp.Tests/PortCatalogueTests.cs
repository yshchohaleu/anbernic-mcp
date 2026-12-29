using System.Net;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Games;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Tests;

public class PortCatalogueTests
{
    private sealed class Answers(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    /// <summary>A handheld whose card has no PortMaster list.</summary>
    private static Answers NoCache() => new(_ => new HttpResponseMessage(HttpStatusCode.NotFound)
    {
        Content = new StringContent("""{"error":"Folder not found"}"""),
    });

    [Theory] // the three shapes PortMaster writes
    [InlineData("""{"info":{"2048.zip":{"attr":{"title":"2048"},"items":["2048.sh","2048"]}}}""")]
    [InlineData("""{"data":{"info":{"2048.zip":{"attr":{"title":"2048"},"items":["2048.sh","2048"]}}}}""")]
    [InlineData("""{"ports":{"2048.zip":{"attr":{"title":"2048"},"items":["2048.sh","2048"]}}}""")]
    public void Parses_port_lists(string json)
    {
        var port = PortCatalogue.Parse(json).Single();

        Assert.Equal("2048", port.Title);
        Assert.Equal("2048.zip", port.Name);
        Assert.Equal(["2048.sh", "2048"], port.Items);
    }

    [Fact]
    public async Task Falls_back_to_github_only_without_a_cache()
    {
        using var client = new DashboardClient(new Uri("http://handheld/"), NoCache());
        var internet = new Answers(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"ports":{"a.zip":{"attr":{"title":"A","runtime":"mono.squashfs"},"items":["A.sh"]}}}"""),
        });

        var list = await new PortCatalogue(internet)
            .GetAsync(new DashboardReader(client), TestContext.Current.CancellationToken);

        var request = Assert.Single(internet.Requests);
        Assert.Equal("https://github.com/PortsMaster/PortMaster-New/releases/latest/download/ports.json",
            request.RequestUri!.AbsoluteUri);
        Assert.Equal("anbernic-mcp", request.Headers.UserAgent.ToString());
        Assert.Contains("GitHub", list.Source);
        Assert.Equal("mono.squashfs", list.Ports.Single().Runtime);
    }

    [Fact]
    public async Task An_unreachable_github_is_said_plainly()
    {
        using var client = new DashboardClient(new Uri("http://handheld/"), NoCache());
        var internet = new Answers(_ => throw new HttpRequestException("no network"));

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => new PortCatalogue(internet)
                .GetAsync(new DashboardReader(client), TestContext.Current.CancellationToken));

        Assert.Equal(ErrorKind.Unavailable, error.Kind);
    }
}
