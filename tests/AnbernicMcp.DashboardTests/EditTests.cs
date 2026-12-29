using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using AnbernicMcp.Reading;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class EditTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private const string Settings = "/mnt/mmc/MUOS/pickles/settings/example.ini";
    private const string RetroArch = "/opt/muos/share/info/config/retroarch.cfg";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DevicePath SettingsPath = DevicePath.Of("mmc", "MUOS/pickles/settings/example.ini");
    private static readonly DevicePath RetroArchPath = DevicePath.Of("system", "share/info/config/retroarch.cfg");

    private readonly string _backups = Directory.CreateTempSubdirectory("anbernic-edit").FullName;
    private PendingChanges _changes = null!;
    private EditPlanner _planner = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        var client = await dashboard.UnlockedClientAsync();
        var cards = new DashboardReaders(client);
        _changes = new PendingChanges(TimeProvider.System, new DashboardRoute(
            new DeviceWriter(client, new BackupStore(_backups, TimeProvider.System))), cards);
        _planner = new EditPlanner(cards, new DeviceState(client, TimeProvider.System), _changes);
    }

    public async ValueTask DisposeAsync()
    {
        await dashboard.ResetCardsAsync();
        Directory.Delete(_backups, recursive: true);
    }

    private Task Write(string path, string text) => dashboard.WriteFileAsync(path, Encoding.UTF8.GetBytes(text));

    private async Task<string?> Read(string path) =>
        await dashboard.ReadFileAsync(path) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    private Task<PlannedChange> Plan(DevicePath file, string find, string replace) =>
        _planner.PlanAsync(file, [new Replacement(find, replace)], Ct);

    private Task<string> Apply(PlannedChange change) => _changes.ApplyAsync(change.Id, change.Summary, null, Ct);

    private IEnumerable<string> KeptFiles() => Directory.EnumerateFiles(_backups, "*", SearchOption.AllDirectories);

    [Fact]
    public async Task Edit_applies_and_keeps_the_old_file()
    {
        await Write(Settings, "video_scale = 2\n");

        var change = await Plan(SettingsPath, "video_scale = 2", "video_scale = 3");
        Assert.Equal("Edit mmc/MUOS/pickles/settings/example.ini: 1 replacement", change.Summary);
        Assert.Contains("+video_scale = 3", change.Details);
        Assert.Equal("video_scale = 2\n", await Read(Settings));
        await Apply(change);

        Assert.Equal("video_scale = 3\n", await Read(Settings));
        var kept = Assert.Single(KeptFiles());
        Assert.Equal("video_scale = 2\n", await File.ReadAllTextAsync(kept, Ct));
        Assert.EndsWith(Path.Combine("mmc", "MUOS", "pickles", "settings", "example.ini"), kept);
        Assert.StartsWith(Path.Combine(_backups, "replaced"), kept);
    }

    [Fact]
    public async Task The_name_is_matched_without_regard_to_case_on_a_card()
    {
        await Write("/mnt/mmc/MUOS/pickles/settings/Example.INI", "a = 1\n");

        await Apply(await Plan(SettingsPath, "a = 1", "a = 2"));

        Assert.Equal("a = 2\n", await Read("/mnt/mmc/MUOS/pickles/settings/Example.INI"));
        Assert.Null(await Read(Settings));
        Assert.Single(KeptFiles());
    }

    [Fact]
    public async Task Windows_line_endings_and_a_byte_order_mark_are_kept()
    {
        await dashboard.WriteFileAsync(Settings, [0xEF, 0xBB, 0xBF, .. "a = 1\r\nb = 2\r\n"u8]);

        await Apply(await Plan(SettingsPath, "a = 1\nb = 2", "a = 1\nb = 3"));

        byte[] expected = [0xEF, 0xBB, 0xBF, .. "a = 1\r\nb = 3\r\n"u8];
        Assert.Equal(expected, await dashboard.ReadFileAsync(Settings));
    }

    [Fact]
    public async Task Creates_a_missing_override_file()
    {
        var path = DevicePath.Of("system", "share/info/config/PCSX-ReARMed/Crash.cfg");

        var change = await Plan(path, "", "video_smooth = \"false\"\n");
        Assert.StartsWith("Create system/share/info/config/PCSX-ReARMed/Crash.cfg", change.Summary);
        await Apply(change);

        Assert.Equal("video_smooth = \"false\"\n",
            await Read("/opt/muos/share/info/config/PCSX-ReARMed/Crash.cfg"));
        Assert.Empty(KeptFiles());
    }

    [Fact]
    public async Task Refuses_to_change_a_secret()
    {
        await Write(RetroArch, "cheevos_password = \"hunter2\"\nvideo_scale = \"2\"\n");

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => Plan(RetroArchPath, "cheevos_password = \"hunter2\"", "cheevos_password = \"x\""));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.DoesNotContain("hunter2", error.Message);
    }

    [Fact]
    public async Task Guessing_at_a_hidden_value_tells_nothing()
    {
        await Write(RetroArch, "cheevos_password = \"hunter2\"\nvideo_scale = \"2\"\n");

        var right = await Assert.ThrowsAsync<AnbernicException>(() => Plan(RetroArchPath, "hunter", "x"));
        var wrong = await Assert.ThrowsAsync<AnbernicException>(() => Plan(RetroArchPath, "zzzzzz", "x"));

        Assert.Equal(wrong.Kind, right.Kind);
        Assert.Equal(wrong.Message, right.Message);
    }

    [Fact]
    public async Task Diff_masks_secrets()
    {
        await Write(RetroArch, "cheevos_password = \"hunter2\"\nvideo_scale = \"2\"\n");

        var change = await Plan(RetroArchPath, "video_scale = \"2\"", "video_scale = \"3\"");

        Assert.DoesNotContain(change.Details, line => line.Contains("hunter2"));
        Assert.Contains(change.Details, line => line.Contains("cheevos_password = ********"));
    }

    [Fact]
    public async Task Non_utf8_file_is_refused()
    {
        await dashboard.WriteFileAsync(Settings, [0xFF, 0xFE, 0x41]);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Plan(SettingsPath, "A", "B"));

        Assert.Equal(ErrorKind.Invalid, error.Kind);
        Assert.Equal([0xFF, 0xFE, 0x41], await dashboard.ReadFileAsync(Settings));
    }

    [Fact]
    public async Task File_changed_after_the_plan_is_not_overwritten()
    {
        await Write(Settings, "a = 1\n");
        var change = await Plan(SettingsPath, "a = 1", "a = 2");
        await Write(Settings, "a = 9\n");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Equal("a = 9\n", await Read(Settings));
    }

    [Fact]
    public async Task Not_applied_while_a_game_runs()
    {
        await Write(Settings, "a = 1\n");
        var change = await Plan(SettingsPath, "a = 1", "a = 2");
        await dashboard.SetRunningAsync("retroarch", "Crash");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));
        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Equal("a = 1\n", await Read(Settings));

        await dashboard.SetRunningAsync("muxfrontend");
        await Apply(change);
        Assert.Equal("a = 2\n", await Read(Settings));
    }

    [Theory]
    [InlineData("boot", "config.txt")]
    [InlineData("system", "script/start.sh")]
    public async Task Protected_places_are_refused_at_plan_time(string root, string path)
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => Plan(DevicePath.Of(root, path), "", "x"));

        Assert.Equal(ErrorKind.Refused, error.Kind);
    }

    [Fact]
    public async Task Guessing_in_two_steps_tells_nothing_either()
    {
        await Write(RetroArch, "cheevos_password = \"hunter2\"\nvideo_scale = \"2\"\n");

        // Put the guess into the file with one replacement, then look for it with another.
        async Task<string> Outcome(string guess)
        {
            try
            {
                await _planner.PlanAsync(RetroArchPath,
                    [new("video_scale = \"2\"", $"video_scale = \"2\"\n# {guess}"), new(guess, "zz")], Ct);
                return "planned";
            }
            catch (AnbernicException e)
            {
                return e.Kind.ToString();
            }
        }

        Assert.Equal(await Outcome("zzzzzz"), await Outcome("hunter"));
    }

    [Fact]
    public async Task A_value_beside_a_secret_can_be_edited_in_one_line_json()
    {
        await Write(Settings, "{\"password\":\"b\",\"n\":1}");

        var change = await Plan(SettingsPath, "\"n\":1", "\"n\":2");
        await Apply(change);

        Assert.Equal("{\"password\":\"b\",\"n\":2}", await Read(Settings));
    }

    [Fact]
    public async Task A_backup_that_cannot_be_written_stops_the_edit_and_says_so()
    {
        await Write(Settings, "a = 1\n");
        var notAFolder = Path.Combine(_backups, "file");
        await File.WriteAllTextAsync(notAFolder, "", Ct);
        var client = await dashboard.UnlockedClientAsync();
        var cards = new DashboardReaders(client);
        var changes = new PendingChanges(TimeProvider.System, new DashboardRoute(
            new DeviceWriter(client, new BackupStore(notAFolder, TimeProvider.System))), cards);
        var planner = new EditPlanner(cards, new DeviceState(client, TimeProvider.System), changes);
        var change = await planner.PlanAsync(SettingsPath, [new("a = 1", "a = 2")], Ct);

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => changes.ApplyAsync(change.Id, change.Summary, null, Ct));

        Assert.Contains("Nothing on the handheld was changed", error.Message);
        Assert.Equal("a = 1\n", await Read(Settings));
    }

    [Fact]
    public async Task A_find_is_counted_only_in_what_is_shown()
    {
        await Write(Settings, "password = \"abc\"\nmode = 0\n");

        var change = await Plan(SettingsPath, "0", "1");
        await Apply(change);

        Assert.Equal("password = \"abc\"\nmode = 1\n", await Read(Settings));
    }
}
