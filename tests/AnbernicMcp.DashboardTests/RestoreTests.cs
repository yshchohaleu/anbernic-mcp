using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;
using AnbernicMcp.Saves;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class RestoreTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private const string A = "/mnt/mmc/MUOS/save/file/a.srm";
    private const string B = "/mnt/mmc/MUOS/pickles/sram/b.srm";
    private const string C = "/mnt/mmc/MUOS/pickles/state/core/c.state";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A fixed date in UTC, so that the summary can be checked to the letter.</summary>
    private sealed class December20th : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 20, 14, 30, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-restore").FullName;
    private DashboardClient _client = null!;
    private PendingChanges _changes = null!;
    private SaveBackups _saves = null!;
    private string _backup = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _client = await dashboard.UnlockedClientAsync();
        var store = new BackupStore(_pc, new December20th());
        var cards = new DashboardReaders(_client);
        _changes = new PendingChanges(
            TimeProvider.System, new DashboardRoute(new DeviceWriter(_client, store)), cards);
        _saves = new SaveBackups(cards, new CardLayout(), new DeviceState(_client, TimeProvider.System),
            store, _changes, new December20th());

        await Card(A, "save a");
        await Card(B, "save b");
        await Card(C, "state c");
        _backup = (await _saves.CreateAsync(null, Ct)).Name;
    }

    public async ValueTask DisposeAsync()
    {
        await dashboard.ResetCardsAsync();
        Directory.Delete(_pc, recursive: true);
    }

    private Task Card(string path, string text) => dashboard.WriteFileAsync(path, Encoding.UTF8.GetBytes(text));

    private async Task<string?> OnCard(string path) =>
        await dashboard.ReadFileAsync(path) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    private Task<PlannedChange> Plan(string? only = null, string? backup = null) =>
        _saves.PlanRestoreAsync(backup ?? _backup, only, Ct);

    private Task<string> Apply(PlannedChange change) => _changes.ApplyAsync(change.Id, change.Summary, null, Ct);

    [Fact]
    public async Task Restores_only_what_differs_and_deletes_nothing()
    {
        await Card(A, "SAVE A"); // the same size
        await dashboard.ExecAsync($"rm {B}");
        await Card("/mnt/mmc/MUOS/save/file/new.srm", "made since");

        var change = await Plan();
        Assert.Contains(change.Details, line => line.StartsWith("replace mmc/MUOS/save/file/a.srm"));
        Assert.Contains(change.Details, line => line.StartsWith("add mmc/MUOS/pickles/sram/b.srm"));
        Assert.DoesNotContain(change.Details, line => line.Contains("c.state"));
        await Apply(change);

        Assert.Equal("save a", await OnCard(A));
        Assert.Equal("save b", await OnCard(B));
        Assert.Equal("made since", await OnCard("/mnt/mmc/MUOS/save/file/new.srm"));
        var kept = Assert.Single(Directory.EnumerateFiles(Path.Combine(_pc, "replaced"), "*", SearchOption.AllDirectories));
        Assert.Equal("SAVE A", await File.ReadAllTextAsync(kept, Ct));
    }

    [Fact]
    public async Task Only_limits_to_a_prefix()
    {
        await Card(A, "changed a");
        await Card(B, "changed b");

        var change = await Plan("MUOS/pickles/sram");
        await Apply(change);

        Assert.Equal("changed a", await OnCard(A));
        Assert.Equal("save b", await OnCard(B));
        Assert.Contains("MUOS/pickles/sram", change.Summary);
    }

    [Fact]
    public async Task A_prefix_that_matches_nothing_is_said()
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => Plan("MUOS/pickles/sra"));

        Assert.Equal(ErrorKind.NotFound, error.Kind);
    }

    [Fact]
    public async Task Saves_moved_to_the_other_card_are_restored_there()
    {
        await dashboard.ExecAsync("mkdir -p /mnt/sdcard/MUOS/save");

        var change = await Plan();
        await Apply(change);

        Assert.Equal("save a", await OnCard("/mnt/sdcard/MUOS/save/file/a.srm"));
        Assert.Contains(change.Details, line => line.Contains("was on mmc") && line.Contains("sdcard"));
    }

    [Fact]
    public async Task Damaged_backup_is_refused()
    {
        await Card(A, "changed a");
        await File.WriteAllTextAsync(
            Path.Combine(_pc, "saves", _backup, "mmc", "MUOS", "save", "file", "a.srm"), "SAVE A", Ct);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Plan());

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains("a.srm", error.Message);
    }

    [Fact]
    public async Task A_backup_damaged_after_the_plan_is_not_restored()
    {
        await Card(A, "changed a");
        var change = await Plan();
        await File.WriteAllTextAsync(
            Path.Combine(_pc, "saves", _backup, "mmc", "MUOS", "save", "file", "a.srm"), "SAVE A", Ct);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Equal("changed a", await OnCard(A));
    }

    [Theory]
    [InlineData("..\\x", ErrorKind.Invalid)]
    [InlineData("a/b", ErrorKind.Invalid)]
    [InlineData("..", ErrorKind.Invalid)]
    [InlineData("nope", ErrorKind.NotFound)]
    public async Task Unknown_or_unsafe_backup_name_is_refused(string name, ErrorKind kind)
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => Plan(backup: name));

        Assert.Equal(kind, error.Kind);
    }

    [Fact]
    public async Task A_manifest_cannot_send_a_file_outside_the_save_folders()
    {
        var manifest = Path.Combine(_pc, "saves", _backup, "manifest.json");
        await File.WriteAllTextAsync(manifest,
            (await File.ReadAllTextAsync(manifest, Ct)).Replace("MUOS/save/file/a.srm", "MUOS/bios/a.srm"), Ct);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Plan());

        Assert.Equal(ErrorKind.Refused, error.Kind);
    }

    [Fact]
    public async Task A_save_changed_after_the_plan_is_not_overwritten()
    {
        await Card(A, "changed a");
        var change = await Plan();
        await Card(A, "changed again");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Equal("changed again", await OnCard(A));
    }

    [Fact]
    public async Task Not_applied_while_a_game_runs()
    {
        await Card(A, "changed a");
        var change = await Plan();
        await dashboard.SetRunningAsync("retroarch", "Crash");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Equal("changed a", await OnCard(A));
    }

    [Fact]
    public async Task Nothing_to_restore_makes_no_change()
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => Plan());

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains("already match", error.Message);
    }

    [Fact]
    public async Task Summary_reads_like_the_spec()
    {
        await Card(A, "changed a");
        await Card(B, "changed b");
        await Card(C, "changed c");
        await Card("/mnt/mmc/MUOS/save/file/d.srm", "save d");
        var fuller = (await _saves.CreateAsync(null, Ct)).Name;
        await Card(A, "later a");
        await Card(B, "later b");
        await Card(C, "later c");
        await dashboard.ExecAsync("rm /mnt/mmc/MUOS/save/file/d.srm");

        var change = await Plan(backup: fuller);

        Assert.Equal("Restore saves from 2026-12-20 14:30: replaces 3 files, adds 1", change.Summary);
    }

    [Fact]
    public async Task A_game_started_during_the_upload_stops_the_restore()
    {
        await Card(A, "changed a");
        using var client = new DashboardClient(dashboard.BaseUrl, new InterferingHandler(async request =>
        {
            if (request.Method != HttpMethod.Put) return;
            await dashboard.SetRunningAsync("retroarch", "Crash");
            await Task.Delay(TimeSpan.FromSeconds(2.5), Ct);
        }));
        await client.UnlockAsync(await dashboard.CurrentCodeAsync(), Ct);
        var store = new BackupStore(_pc, new December20th());
        var cards = new DashboardReaders(client);
        var changes = new PendingChanges(
            TimeProvider.System, new DashboardRoute(new DeviceWriter(client, store)), cards);
        var saves = new SaveBackups(cards, new CardLayout(), new DeviceState(client, TimeProvider.System),
            store, changes, new December20th());
        var change = await saves.PlanRestoreAsync(_backup, null, Ct);

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => changes.ApplyAsync(change.Id, change.Summary, null, Ct));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains("Crash", error.Message);
        Assert.Contains("Nothing on the handheld was changed", error.Message);
        Assert.Equal("changed a", await OnCard(A));
    }
}
