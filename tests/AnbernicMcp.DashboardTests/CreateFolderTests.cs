using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Files;
using AnbernicMcp.Reading;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class CreateFolderTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private const string Made = "/mnt/mmc/ROMS/PS/Homebrew";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-mkdir").FullName;
    private readonly ContainerUsb _usb = new(dashboard);
    private readonly DashboardClient _locked = new(dashboard.BaseUrl);
    private PendingChanges _changes = null!;
    private FolderPlanner _planner = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        await dashboard.WriteFileAsync("/mnt/mmc/ROMS/a.chd", [1]);
        Build(await dashboard.UnlockedClientAsync());
    }

    public async ValueTask DisposeAsync()
    {
        _locked.Dispose();
        await dashboard.ResetCardsAsync();
        Directory.Delete(_pc, recursive: true);
    }

    private BackupStore Store() => new(_pc, TimeProvider.System);

    private void Build(DashboardClient client)
    {
        var readers = new DashboardReaders(client);
        _changes = new PendingChanges(
            TimeProvider.System, new DashboardRoute(new DeviceWriter(client, Store())), readers);
        _planner = new FolderPlanner(readers, Parts.Menus(client), _changes);
    }

    private void BuildForCable()
    {
        var readers = new ThroughCable(_usb, _locked);
        _changes = new PendingChanges(TimeProvider.System, new CableRoute(_usb, _locked, Store()), readers);
        _planner = new FolderPlanner(readers, Parts.Menus(_locked), _changes);
    }

    private Task<PlannedChange> Plan(string path, string root = "mmc") => _planner.PlanAsync(root, path, Ct);

    private Task<string> Apply(PlannedChange change) => _changes.ApplyAsync(change.Id, change.Summary, null, Ct);

    private async Task<bool> IsFolder(string path) =>
        (await dashboard.ExecAsync($"[ -d '{path}' ] && echo yes || echo no")).Trim() == "yes";

    private async Task<string> Names(string folder) =>
        (await dashboard.ExecAsync($"find '{folder}' -mindepth 1 -maxdepth 1 -printf '%f\\n' | sort")).Trim();

    [Fact]
    public async Task Plans_and_makes_the_missing_folders()
    {
        var change = await Plan("ROMS/PS/Homebrew");

        Assert.Equal("Create folder mmc/ROMS/PS/Homebrew", change.Summary);
        Assert.Contains("create folder mmc/ROMS/PS", change.Details);
        Assert.Contains("create folder mmc/ROMS/PS/Homebrew", change.Details);
        Assert.False(await IsFolder("/mnt/mmc/ROMS/PS"));

        var result = await Apply(change);

        Assert.StartsWith("Created mmc/ROMS/PS/Homebrew.", result);
        Assert.True(await IsFolder(Made));
    }

    [Fact]
    public async Task Plans_and_makes_one_in_the_config_folder()
    {
        var change = await Plan("share/info/config/My Core", "system");

        await Apply(change);

        Assert.Equal("Create folder system/share/info/config/My Core", change.Summary);
        Assert.True(await IsFolder("/opt/muos/share/info/config/My Core"));
    }

    [Fact]
    public async Task Keeps_the_spelling_the_card_has()
    {
        await dashboard.ExecAsync("mkdir -p /mnt/mmc/ROMS/PS");
        var before = await Names("/mnt/mmc");

        var change = await Plan("roms/ps/New");
        await Apply(change);

        Assert.Equal("Create folder mmc/ROMS/PS/New", change.Summary);
        Assert.Equal("New", await Names("/mnt/mmc/ROMS/PS"));
        Assert.Equal(before, await Names("/mnt/mmc"));
    }

    [Fact]
    public async Task A_trailing_slash_is_the_same_folder()
    {
        var change = await Plan("ROMS/Homebrew/");

        Assert.Equal("Create folder mmc/ROMS/Homebrew", change.Summary);
    }

    [Fact]
    public async Task Says_when_plan_remove_will_not_take_it_away()
    {
        const string note = "plan_remove will not remove mmc/Mine: it would have to be deleted by hand";

        Assert.Contains(note, (await Plan("Mine")).Details);
        Assert.DoesNotContain((await Plan("ROMS/Mine")).Details, line => line.StartsWith("plan_remove"));
    }

    [Theory]
    [InlineData("mmc", "ROMS", ErrorKind.Refused, "mmc/ROMS is already there.")]
    [InlineData("mmc", "roms/", ErrorKind.Refused, "mmc/ROMS is already there.")]
    [InlineData("mmc", "ROMS/a.chd", ErrorKind.Refused, "mmc/ROMS/a.chd is a file.")]
    [InlineData("mmc", "ROMS/a.chd/x", ErrorKind.Refused, "mmc/ROMS/a.chd is a file.")]
    [InlineData("boot", "x", ErrorKind.Refused, "Refusing to write boot/x: the boot partition is never written.")]
    [InlineData("mmc", "ROMS/.hidden", ErrorKind.Refused, "Refusing to write mmc/ROMS/.hidden: names starting")]
    [InlineData("mmc", "ROMS/Best: of", ErrorKind.Invalid, "The folder name 'Best: of' cannot be used")]
    [InlineData("mmc", "ROMS/Games.", ErrorKind.Invalid, "The folder name 'Games.' cannot be used")]
    [InlineData("mmc", "ROMS/Games ", ErrorKind.Invalid, "The folder name 'Games' cannot be used")]
    public async Task Refuses(string root, string path, ErrorKind kind, string said)
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => Plan(path, root));

        Assert.Equal(kind, error.Kind);
        Assert.StartsWith(said, error.Message);
    }

    [Fact]
    public async Task A_storage_that_is_not_there_is_said()
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => Plan("games", "usb"));

        Assert.Equal(ErrorKind.NotFound, error.Kind);
        Assert.Equal("The storage usb is not available on the handheld.", error.Message);
    }

    [Fact]
    public async Task A_second_card_that_is_out_is_said_over_the_cable()
    {
        _usb.SecondCard = false;
        BuildForCable();

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Plan("ROMS/New", "sdcard"));

        Assert.Equal("The storage sdcard is not available on the handheld.", error.Message);
    }

    [Fact]
    public async Task A_folder_that_appears_before_apply_stops_it()
    {
        var change = await Plan("ROMS/PS/Homebrew");
        await dashboard.ExecAsync($"mkdir -p {Made}");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Equal("mmc/ROMS/PS/Homebrew is already there.", error.Message);
    }

    [Fact]
    public async Task A_card_that_changed_since_the_plan_stops_it()
    {
        await dashboard.ExecAsync("mkdir -p /mnt/mmc/ROMS/PS");
        var change = await Plan("ROMS/PS/Homebrew");
        await dashboard.ExecAsync("rmdir /mnt/mmc/ROMS/PS");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Equal(
            "What is on the way to mmc/ROMS/PS/Homebrew has changed since the folder was planned. Plan it again.",
            error.Message);
        Assert.False(await IsFolder("/mnt/mmc/ROMS/PS"));
    }

    [Fact]
    public async Task A_running_game_stops_it()
    {
        var change = await Plan("ROMS/PS/Homebrew");
        await dashboard.SetRunningAsync("retroarch", "Crash");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.False(await IsFolder(Made));
    }

    [Fact]
    public async Task A_locked_handheld_asks_for_the_code()
    {
        Build(_locked);
        var change = await Plan("ROMS/PS/Homebrew");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Equal(ErrorKind.NeedsUnlock, error.Kind);
        Assert.False(await IsFolder(Made));
    }

    // stop_copy cancels the change, and then says that nothing on the handheld was changed.
    [Fact]
    public async Task Giving_up_once_the_folder_is_asked_for_does_not_stop_it()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var asked = false;
        using var client = new DashboardClient(dashboard.BaseUrl, new InterferingHandler(request =>
        {
            // The look that follows the request to make it.
            if (asked) stop.Cancel();
            asked |= request.RequestUri!.AbsolutePath.Contains("/mkdir/");
            return Task.CompletedTask;
        }));
        await client.UnlockAsync(await dashboard.CurrentCodeAsync(), Ct);
        Build(client);
        var change = await Plan("ROMS/PS/Homebrew");

        var result = await _changes.ApplyAsync(change.Id, change.Summary, null, stop.Token);

        Assert.True(stop.IsCancellationRequested);
        Assert.StartsWith("Created mmc/ROMS/PS/Homebrew.", result);
        Assert.True(await IsFolder(Made));
    }

    [Fact]
    public async Task Over_the_cable_it_needs_no_code()
    {
        BuildForCable();

        var result = await Apply(await Plan("ROMS/PS/Homebrew"));

        Assert.EndsWith("Done over the USB cable.", result);
        Assert.True(await IsFolder(Made));
    }
}
