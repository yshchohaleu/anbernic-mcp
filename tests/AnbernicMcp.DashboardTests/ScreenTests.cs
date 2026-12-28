using AnbernicMcp.Dashboard;
using AnbernicMcp.Screen;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class ScreenTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private ScreenCapture _screen = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _screen = new ScreenCapture(await dashboard.UnlockedClientAsync(), TimeProvider.System);
    }

    public async ValueTask DisposeAsync() => await dashboard.ResetCardsAsync();

    private async Task<long> TakenAt() => long.Parse(await dashboard.ExecAsync("stat -c %Y /run/fake/screen.png"));

    [Fact]
    public async Task Returns_a_png()
    {
        var picture = await _screen.CaptureAsync(Ct);

        Assert.Equal(PngSignature, picture[..8]);
    }

    [Fact]
    public async Task Two_captures_in_a_row_both_succeed()
    {
        await _screen.CaptureAsync(Ct);
        var first = await TakenAt();

        var picture = await _screen.CaptureAsync(Ct);

        Assert.Equal(PngSignature, picture[..8]);
        // A new picture, not the one already there: the dashboard allows one every 10 seconds.
        Assert.True(await TakenAt() > first);
    }

    [Fact]
    public async Task Private_screen_is_reported()
    {
        await dashboard.ExecAsync("touch /run/fake/hidden");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => _screen.CaptureAsync(Ct));

        Assert.Equal(ErrorKind.Unavailable, error.Kind);
        Assert.Contains("leave that screen", error.Message);
    }

    [Fact]
    public async Task Needs_unlock()
    {
        using var locked = new DashboardClient(dashboard.BaseUrl);

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => new ScreenCapture(locked, TimeProvider.System).CaptureAsync(Ct));

        Assert.Equal(ErrorKind.NeedsUnlock, error.Kind);
    }
}
