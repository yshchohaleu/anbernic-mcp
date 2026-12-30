using System.Diagnostics;
using System.Net;
using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using AnbernicMcp.Games;
using AnbernicMcp.Reading;
using AnbernicMcp.Removal;
using AnbernicMcp.Saves;

namespace AnbernicMcp.DashboardTests;

/// <summary>Wi-Fi as a second opinion: asked when it answers, and never waited for long.</summary>
[Collection("dashboard")]
public class WifiTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private const string Unchecked = "that no game is running";
    private const string PlanNote = "Wi-Fi does not answer: it cannot be checked that no game is running";
    private const string NoList =
        "The list of systems has not been fetched from the handheld yet. Turn on Wi-Fi once.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-wifi").FullName;
    private readonly ContainerUsb _usb = new(dashboard);
    private readonly Clock _clock = new();
    // Gets no answer, as with Wi-Fi off.
    private readonly DashboardClient _silent = new(dashboard.BaseUrl, new DroppingHandler(_ => true));
    private DashboardClient _live = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _live = await dashboard.UnlockedClientAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _silent.Dispose();
        Directory.Delete(_pc, recursive: true);
        await dashboard.ResetCardsAsync();
    }

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Passed { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Passed.Ticks;
    }

    /// <summary>A handheld that says nothing at all.</summary>
    private sealed class Mute : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new UnreachableException();
        }
    }

    private sealed class NoInternet : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    private Task Card(string path, string text) => dashboard.WriteFileAsync(path, Encoding.UTF8.GetBytes(text));

    private Menus MenusOver(DashboardClient client) =>
        new(new DeviceState(client, TimeProvider.System), new WifiCheck(client, _clock));

    private static ApplyContext Context(bool overUsb) => new("id", null, null!, null!, overUsb);

    private BackupStore Store() => new(_pc, TimeProvider.System);

    private Catalogues CataloguesOver(DashboardClient client, string pc) =>
        new(client, new CardLayout(), new WifiCheck(client, _clock), new BackupStore(pc, TimeProvider.System));

    private PendingChanges Changes(DashboardClient client, ICardReaders cards) =>
        new(TimeProvider.System, new DashboardRoute(new DeviceWriter(client, Store())), cards);

    private SaveBackups Saves(DashboardClient client, PendingChanges? changes = null)
    {
        var cards = new ThroughCable(_usb, client);
        return new SaveBackups(cards, new CardLayout(), MenusOver(client), Store(),
            changes ?? Changes(client, cards), TimeProvider.System);
    }

    private DeviceOverviews Overviews(DashboardClient client, ICardReaders cards) =>
        new(client, new DeviceState(client, TimeProvider.System), new CardLayout(), cards, new WifiCheck(client, _clock));

    [Fact]
    public async Task Silence_is_found_out_in_seconds_and_remembered()
    {
        var handheld = new Mute();
        using var client = new DashboardClient(dashboard.BaseUrl, handheld);
        var wifi = new WifiCheck(client, _clock);
        var watch = Stopwatch.StartNew();

        Assert.False(await wifi.AnswersAsync(Ct));
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        Assert.False(await wifi.AnswersAsync(Ct));
        Assert.Equal(1, handheld.Requests);

        _clock.Passed += TimeSpan.FromSeconds(31);
        Assert.False(await wifi.AnswersAsync(Ct));
        Assert.Equal(2, handheld.Requests);
    }

    // The dashboard can say who is signed in and then stop.
    [Fact]
    public async Task A_question_has_seconds_too_and_no_answer_to_it_is_remembered()
    {
        var wifi = new WifiCheck(_live, _clock);
        var asked = 0;
        async Task<string?> Slow(CancellationToken limit)
        {
            asked++;
            await Task.Delay(TimeSpan.FromSeconds(20), limit);
            return "too late";
        }

        var watch = Stopwatch.StartNew();

        Assert.Equal(new Answer(false, null), await wifi.AskAsync(Slow, Ct));
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        Assert.Equal(new Answer(false, null), await wifi.AskAsync(Slow, Ct));
        Assert.Equal(1, asked);
    }

    [Theory]
    [InlineData(ErrorKind.Unreachable, false)]
    [InlineData(ErrorKind.NotFound, true)]
    public async Task Only_a_lost_connection_counts_as_silence(ErrorKind failure, bool answersAfter)
    {
        var wifi = new WifiCheck(_live, _clock);

        await wifi.AskAsync(_ => throw new AnbernicException(failure, "no"), Ct);

        Assert.Equal(answersAfter, await wifi.AnswersAsync(Ct));
    }

    [Fact]
    public async Task Giving_up_is_not_silence()
    {
        var wifi = new WifiCheck(_live, _clock);
        using var gaveUp = new CancellationTokenSource();
        await gaveUp.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wifi.AnswersAsync(gaveUp.Token));

        Assert.True(await wifi.AnswersAsync(Ct));
    }

    [Theory]
    [InlineData("menus", true, null, false)]
    [InlineData("running", true, ErrorKind.Refused, false)]
    [InlineData("running", false, ErrorKind.Refused, false)]
    [InlineData("silent", true, null, true)]
    [InlineData("frozen", true, null, true)]
    [InlineData("frozen", false, ErrorKind.Unavailable, false)]
    public async Task A_running_game_stops_a_usb_change_only_when_Wi_Fi_can_say_so(
        string handheld, bool overUsb, ErrorKind? refused, bool notChecked)
    {
        if (handheld == "running") await dashboard.SetRunningAsync("retroarch", "Crash");
        if (handheld == "frozen") await dashboard.ExecAsync("touch /run/fake/frozen");
        var context = Context(overUsb);

        var error = await Record.ExceptionAsync(
            () => MenusOver(handheld == "silent" ? _silent : _live).EnsureAsync(context, Ct));

        if (refused is null) Assert.Null(error);
        else Assert.Equal(refused, Assert.IsType<AnbernicException>(error).Kind);
        Assert.Equal(notChecked ? 1 : 0, context.NotChecked.Count(item => item == Unchecked));
    }

    [Fact]
    public async Task What_was_checked_last_is_what_is_reported()
    {
        var off = true;
        using var client = new DashboardClient(dashboard.BaseUrl, new DroppingHandler(_ => off));
        var menus = MenusOver(client);
        var context = Context(overUsb: true);
        await menus.EnsureAsync(context, Ct);
        Assert.Equal([Unchecked], context.NotChecked.ToArray());

        off = false;
        _clock.Passed += TimeSpan.FromSeconds(31);
        await menus.EnsureAsync(context, Ct);

        Assert.Empty(context.NotChecked);
    }

    [Fact]
    public async Task The_list_of_systems_is_kept()
    {
        var fetched = await CataloguesOver(_live, _pc).CoresAsync(true, Ct);

        var kept = await CataloguesOver(_silent, _pc).CoresAsync(true, Ct);
        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => CataloguesOver(_silent, Path.Combine(_pc, "never")).CoresAsync(true, Ct));

        Assert.Equal(fetched.Systems.Select(system => system.Name), kept.Systems.Select(system => system.Name));
        Assert.True(File.Exists(Path.Combine(_pc, "cache", "core.json")));
        Assert.Equal(ErrorKind.Unavailable, error.Kind);
        Assert.Equal(NoList, error.Message);
    }

    // The three seconds are for the cable's sake. Without it there is nothing else to fall back on.
    [Fact]
    public async Task Without_the_cable_a_slow_handheld_is_waited_for_as_before()
    {
        using var slow = new DashboardClient(
            dashboard.BaseUrl, new InterferingHandler(_ => Task.Delay(TimeSpan.FromSeconds(4), Ct)));

        var cores = await CataloguesOver(slow, _pc).CoresAsync(false, Ct);

        Assert.NotEmpty(cores.Systems);
    }

    [Fact]
    public async Task Installing_without_Wi_Fi_or_a_kept_list_writes_nothing()
    {
        var game = Path.Combine(_pc, "Game.chd");
        await File.WriteAllTextAsync(game, "game", Ct);
        var cards = new ThroughCable(_usb, _silent);
        var layout = new CardLayout();
        var planner = new InstallPlanner(cards, layout, CataloguesOver(_silent, _pc), new BiosInspector(layout),
            new DeviceWriter(_silent, Store()), Changes(_silent, cards));

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => planner.PlanAsync(new InstallRequest("PS1", "Game", [game], null, null, false, []), Ct));

        Assert.Equal(NoList, error.Message);
        Assert.Empty(_usb.Log);
    }

    [Fact]
    public async Task A_game_is_checked_without_Wi_Fi_once_the_list_is_kept()
    {
        await CataloguesOver(_live, _pc).CoresAsync(true, Ct);
        var layout = new CardLayout();
        var check = new GameCheck(new ThroughCable(_usb, _silent), new DeviceState(_silent, TimeProvider.System),
            new WifiCheck(_silent, _clock), layout, CataloguesOver(_silent, _pc), new BiosInspector(layout),
            new PortCatalogue(new NoInternet()));

        var report = await check.CheckAsync("2048", "PS1", Ct);

        Assert.Null(report.Model);
        Assert.Null(report.Version);
        Assert.Equal("Sony PlayStation", report.System!.Name);
        Assert.Equal(["mmc", "sdcard"], report.FreeBytes.Keys.Order().ToArray());
    }

    [Fact]
    public async Task A_backup_with_no_answer_says_it_could_not_tell()
    {
        await Card("/mnt/mmc/MUOS/save/file/a.srm", "save a");
        // A backup made before this could be unknown.
        var old = Directory.CreateDirectory(Path.Combine(_pc, "saves", "2026-01-01_000000"));
        await File.WriteAllTextAsync(Path.Combine(old.FullName, "manifest.json"),
            """{"createdAt":"2026-01-01T00:00:00+00:00","gameWasRunning":false,"files":[]}""", Ct);
        var saves = Saves(_silent);

        var backup = await saves.CreateAsync(null, Ct);

        Assert.Null(backup.GameWasRunning);
        Assert.Equal(new bool?[] { null, false }, saves.List().Select(listed => listed.GameWasRunning).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_backup_over_the_cable_tells_whether_a_game_was_running_when_Wi_Fi_can(bool running)
    {
        await Card("/mnt/mmc/MUOS/save/file/a.srm", "save a");
        if (running) await dashboard.SetRunningAsync("retroarch", "Crash");
        // The status is rewritten every second, and a backup takes it as it is.
        await Task.Delay(TimeSpan.FromSeconds(2.5), Ct);

        var backup = await Saves(_live).CreateAsync(null, Ct);

        Assert.Equal(running, backup.GameWasRunning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_plan_says_beforehand_what_cannot_be_checked(bool answers)
    {
        await Card("/mnt/mmc/MUOS/save/file/a.srm", "save a");
        await Card("/mnt/mmc/ROMS/PS/Game.chd", "game");
        var client = answers ? _live : _silent;
        var cards = new ThroughCable(_usb, client);
        var changes = Changes(client, cards);
        var saves = Saves(client, changes);
        var backup = await saves.CreateAsync(null, Ct);
        await Card("/mnt/mmc/MUOS/save/file/a.srm", "save b");

        var edit = await new EditPlanner(cards, MenusOver(client), changes).PlanAsync(
            DevicePath.Of("mmc", "MUOS/save/file/a.srm"), [new Replacement("save b", "save c")], Ct);
        var removal = await new RemovalPlanner(cards, MenusOver(client), Store(), changes)
            .PlanAsync("mmc", ["ROMS/PS/Game.chd"], true, Ct);
        var restore = await saves.PlanRestoreAsync(backup.Name, null, Ct);

        Assert.All([edit, removal, restore], plan => Assert.Equal(!answers, plan.Details.Contains(PlanNote)));
    }

    [Fact]
    public async Task Status_without_Wi_Fi_shows_the_cards_and_says_what_is_missing()
    {
        var status = await Overviews(_silent, new ThroughCable(_usb, _silent)).ReadAsync(Ct);

        Assert.Equal(["mmc", "sdcard"], status.Cards.ToArray());
        Assert.Equal(["mmc", "sdcard"], status.FreeBytes!.Keys.Order().ToArray());
        Assert.Equal(("mmc/MUOS/save", "mmc/MUOS/bios"), (status.SavesFolder, status.BiosFolder));
        Assert.StartsWith("mmc/", status.SettingsSavesFolder);
        Assert.Null(status.Model);
        Assert.Null(status.Version);
        Assert.Null(status.BatteryPercent);
        Assert.Null(status.RunningGame);
        Assert.Null(status.Unlocked);
        Assert.Null(status.Storage);
        Assert.Equal(["Wi-Fi did not answer: battery, versions and what is running are not known."],
            status.Warnings.ToArray());
    }

    [Fact]
    public async Task Status_over_the_cable_with_Wi_Fi_is_as_full_as_ever()
    {
        var status = await Overviews(_live, new ThroughCable(_usb, _live)).ReadAsync(Ct);

        Assert.Equal(("Anbernic RG40XX-H", "2606.0", 80), (status.Model, status.Version, status.BatteryPercent));
        Assert.True(status.Unlocked);
        Assert.NotNull(status.Storage);
        Assert.NotNull(status.Runtime);
        Assert.Null(status.FreeBytes);
        Assert.Empty(status.Warnings);
    }

    [Fact]
    public async Task Status_with_neither_way_fails_as_before()
    {
        var overviews = Overviews(_silent, new DashboardReaders(_silent));

        var error = await Assert.ThrowsAsync<AnbernicException>(() => overviews.ReadAsync(Ct));

        Assert.Equal(ErrorKind.Unreachable, error.Kind);
    }
}
