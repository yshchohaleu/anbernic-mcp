using System.Net;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Screen;

namespace AnbernicMcp.Tests;

public class ScreenErrorTests
{
    /// <summary>Stands in for a dashboard whose settings forbid Remote View.</summary>
    private sealed class Answers(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("""{"error":"no"}""") });
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "Turn on Remote View")]
    [InlineData(HttpStatusCode.Forbidden, "Turn on Authentication")]
    public async Task Says_which_setting_is_off(HttpStatusCode status, string advice)
    {
        using var client = new DashboardClient(new Uri("http://handheld/"), new Answers(status));
        var screen = new ScreenCapture(client, TimeProvider.System);

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => screen.CaptureAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ErrorKind.Unavailable, error.Kind);
        Assert.Contains(advice, error.Message);
    }
}
