using AnbernicMcp.Dashboard;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class UnlockTests(DashboardFixture dashboard)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Locked_until_the_code_is_sent()
    {
        using var client = new DashboardClient(dashboard.BaseUrl);

        var before = await client.GetAuthAsync(Ct);
        Assert.True(before.Required);
        Assert.False(before.Unlocked);
        var locked = await Assert.ThrowsAsync<AnbernicException>(() => client.EnsureUnlockedAsync(Ct));
        Assert.Equal(ErrorKind.NeedsUnlock, locked.Kind);

        await client.UnlockAsync(await dashboard.CurrentCodeAsync(), Ct);

        Assert.True((await client.GetAuthAsync(Ct)).Unlocked);
        await client.EnsureUnlockedAsync(Ct);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("abcdef")]
    public async Task A_malformed_code_is_not_sent(string code)
    {
        var counting = new CountingHandler();
        using var client = new DashboardClient(dashboard.BaseUrl, counting);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => client.UnlockAsync(code, Ct));

        Assert.Equal(ErrorKind.Invalid, error.Kind);
        Assert.Equal(0, counting.Requests);
    }

    // Keep this the only wrong-code test: five wrong codes lock the client out.
    [Fact]
    public async Task A_wrong_code_is_reported()
    {
        using var client = new DashboardClient(dashboard.BaseUrl);
        var wrong = await dashboard.CurrentCodeAsync() == "000000" ? "111111" : "000000";

        var error = await Assert.ThrowsAsync<AnbernicException>(() => client.UnlockAsync(wrong, Ct));

        Assert.Equal(ErrorKind.NeedsUnlock, error.Kind);
        Assert.Contains("wrong or has expired", error.Message);
    }

    [Fact]
    public async Task Lists_both_cards()
    {
        using var client = new DashboardClient(dashboard.BaseUrl);

        var ids = (await client.GetRootsAsync(Ct)).Select(root => root.Id).ToList();

        Assert.Contains("mmc", ids);
        Assert.Contains("sdcard", ids);
        Assert.Contains("system", ids);
        Assert.Contains("boot", ids);
        Assert.DoesNotContain("usb", ids);
    }

    [Fact]
    public async Task Unreachable_host_says_so()
    {
        using var client = new DashboardClient(new Uri("http://127.0.0.1:1/"));

        var error = await Assert.ThrowsAsync<AnbernicException>(() => client.GetAuthAsync(Ct));

        Assert.Equal(ErrorKind.Unreachable, error.Kind);
        Assert.Contains("ANBERNIC_URL", error.Message);
    }
}
