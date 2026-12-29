using System.Text;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using AnbernicMcp.Reading;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class FileReaderTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DevicePath Log = DevicePath.Of("mmc", "MUOS/log/test.log");

    private FileReader _reader = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _reader = new FileReader(new DashboardReaders(await dashboard.UnlockedClientAsync()));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Task Write(string text) => dashboard.WriteFileAsync("/mnt/mmc/MUOS/log/test.log", Encoding.UTF8.GetBytes(text));

    private static string Lines(int count) => string.Concat(Enumerable.Range(1, count).Select(n => $"line {n}\n"));

    [Fact]
    public async Task Tail_returns_the_last_lines()
    {
        await Write(Lines(500));

        var file = await _reader.ReadAsync(Log, 3, Ct);

        Assert.Equal("line 498\nline 499\nline 500\n", file.Text);
        Assert.False(file.Truncated);
    }

    [Fact]
    public async Task Large_file_is_cut_at_100_KB_and_marked_truncated()
    {
        await Write(Lines(20_000));

        var file = await _reader.ReadAsync(Log, null, Ct);

        Assert.StartsWith("line 1\n", file.Text);
        Assert.Equal(FileReader.MaxBytes, file.Text.Length);
        Assert.True(file.TotalBytes > FileReader.MaxBytes);
        Assert.True(file.Truncated);
    }

    [Fact]
    public async Task A_secret_cut_by_the_window_does_not_leak()
    {
        const string secretLine = "password = hunter2\n";
        // The last 100 KB begin in the middle of "hunter2".
        var after = new string('x', FileReader.MaxBytes - (secretLine.Length - 13) - 1) + "\n";
        await Write("first\n" + secretLine + after);

        var file = await _reader.ReadAsync(Log, 10_000, Ct);

        Assert.DoesNotContain("nter2", file.Text);
        Assert.StartsWith("xxx", file.Text);
        Assert.True(file.Truncated);
    }

    [Fact]
    public async Task Binary_file_is_refused()
    {
        await Write("MZ\0\0binary");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => _reader.ReadAsync(Log, null, Ct));

        Assert.Equal(ErrorKind.Invalid, error.Kind);
    }

    [Fact]
    public async Task A_missing_file_is_NotFound()
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => _reader.ReadAsync(Log, null, Ct));

        Assert.Equal(ErrorKind.NotFound, error.Kind);
    }

    [Fact]
    public async Task A_wifi_profile_is_shown_without_its_password()
    {
        await Write("[network]\nssid = home\npass = correct horse\n");

        var file = await _reader.ReadAsync(Log, null, Ct);

        Assert.Equal("[network]\nssid = home\npass = ********\n", file.Text);
    }
}
