using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using AnbernicMcp.Reading;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class FileCopierTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DevicePath Rom = DevicePath.Of("mmc", "ROMS/PS/Game.bin");

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-copy").FullName;
    private DashboardClient _client = null!;

    private string Backups => Path.Combine(_pc, "backups");

    private string Chosen => Path.Combine(_pc, "chosen");

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _client = await dashboard.UnlockedClientAsync();
    }

    public async ValueTask DisposeAsync()
    {
        Directory.Delete(_pc, recursive: true);
        await dashboard.ResetCardsAsync();
    }

    private FileCopier Copier(ICardReaders? readers = null, long? free = null) => new(
        readers ?? new DashboardReaders(_client),
        new BackupStore(Backups, TimeProvider.System, free is null ? null : () => free));

    // Three times what read_file shows, with zero bytes, which it refuses.
    private async Task<byte[]> SomeRom()
    {
        var content = new byte[3 * FileReader.MaxBytes];
        new Random(1).NextBytes(content);
        content[0] = 0;
        await dashboard.WriteFileAsync("/mnt/mmc/ROMS/PS/Game.bin", content);
        return content;
    }

    private sealed class Reports : IProgress<TransferProgress>
    {
        public List<TransferProgress> All { get; } = [];

        public void Report(TransferProgress value) => All.Add(value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_large_binary_file_arrives_whole(bool overUsb)
    {
        var content = await SomeRom();
        using var silent = new DashboardClient(dashboard.BaseUrl, new DroppingHandler(_ => true));
        var copier = Copier(overUsb ? new ThroughCable(new ContainerUsb(dashboard), silent) : null);
        var reports = new Reports();

        var copied = await copier.CopyAsync(Rom, Chosen, reports, Ct);

        Assert.Equal(new CopiedFile("mmc/ROMS/PS/Game.bin", Path.Combine(Chosen, "Game.bin"), content.Length), copied);
        Assert.Equal(content, await File.ReadAllBytesAsync(copied.To, Ct));
        Assert.Equal([copied.To], Directory.GetFiles(Chosen));
        Assert.Equal((content.Length, content.Length), (reports.All[^1].Done, reports.All[^1].Total));
    }

    [Fact]
    public async Task Without_a_folder_each_copy_gets_its_own()
    {
        await SomeRom();

        var first = await Copier().CopyAsync(Rom, null, null, Ct);
        var second = await Copier().CopyAsync(Rom, null, null, Ct);

        Assert.NotEqual(first.To, second.To);
        Assert.All(new[] { first, second }, copied =>
        {
            Assert.True(File.Exists(copied.To));
            Assert.Equal(Path.Combine(Backups, "copied"),
                Path.GetDirectoryName(Path.GetDirectoryName(copied.To)));
        });
    }

    [Fact]
    public async Task A_file_already_on_the_PC_is_never_replaced()
    {
        await SomeRom();
        Directory.CreateDirectory(Chosen);
        var mine = Path.Combine(Chosen, "Game.bin");
        await File.WriteAllTextAsync(mine, "mine", Ct);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Copier().CopyAsync(Rom, Chosen, null, Ct));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains(mine, error.Message);
        Assert.Equal("mine", await File.ReadAllTextAsync(mine, Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_copy_cut_off_leaves_nothing(bool named)
    {
        await SomeRom();
        // Part of it arrives, and then it ends.
        var usb = new ContainerUsb(dashboard) { Received = bytes => bytes[..1000] };

        await Assert.ThrowsAsync<AnbernicException>(() =>
            Copier(new ThroughCable(usb, _client)).CopyAsync(Rom, named ? Chosen : null, null, Ct));

        var where = named ? Chosen : Path.Combine(Backups, "copied");
        Assert.Empty(Directory.GetFileSystemEntries(where));
    }

    [Fact]
    public async Task A_file_that_does_not_fit_is_not_started()
    {
        await SomeRom();

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => Copier(free: 1000).CopyAsync(Rom, Chosen, null, Ct));

        Assert.Equal(ErrorKind.NoSpace, error.Kind);
        Assert.False(Directory.Exists(Chosen));
    }

    [Fact]
    public async Task A_folder_on_the_PC_needs_its_full_path()
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => Copier().CopyAsync(Rom, "chosen", null, Ct));

        Assert.Equal(ErrorKind.Invalid, error.Kind);
        Assert.Contains("full path", error.Message);
    }

    [Theory]
    [InlineData("ROMS/PS/none.bin", ErrorKind.NotFound)]
    [InlineData("ROMS/PS", ErrorKind.Invalid)]
    public async Task What_is_not_a_file_is_refused(string path, ErrorKind expected)
    {
        await SomeRom();

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => Copier().CopyAsync(DevicePath.Of("mmc", path), null, null, Ct));

        Assert.Equal(expected, error.Kind);
        Assert.False(Directory.Exists(Backups));
    }

    [Fact]
    public async Task A_name_Windows_cannot_store_is_changed()
    {
        await dashboard.WriteFileAsync("/mnt/mmc/ROMS/PS/What?.txt", "x"u8.ToArray());

        var copied = await Copier().CopyAsync(DevicePath.Of("mmc", "ROMS/PS/What?.txt"), Chosen, null, Ct);

        Assert.Equal(Path.Combine(Chosen, "What_.txt"), copied.To);
        Assert.True(File.Exists(copied.To));
    }
}
