using System.Net;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;

namespace AnbernicMcp.Tests;

public class DownloadErrorTests
{
    /// <summary>A connection that is reset part way through a file.</summary>
    private sealed class Reset : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("Unable to read data from the transport connection.");

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            throw new IOException("Unable to read data from the transport connection.");
    }

    private sealed class CutOff : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Reset()) });
    }

    [Fact]
    public async Task A_reset_during_a_download_says_the_handheld_is_unreachable()
    {
        using var client = new DashboardClient(new Uri("http://handheld/"), new CutOff());

        var error = await Assert.ThrowsAsync<AnbernicException>(() => client.DownloadAsync(
            DevicePath.Of("mmc", "a.bin"), new MemoryStream(), TestContext.Current.CancellationToken));

        Assert.Equal(ErrorKind.Unreachable, error.Kind);
    }
}
