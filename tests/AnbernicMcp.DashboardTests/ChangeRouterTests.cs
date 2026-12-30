using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using AnbernicMcp.Games;
using AnbernicMcp.Reading;
using AnbernicMcp.Usb;

namespace AnbernicMcp.DashboardTests;

/// <summary>Which way a change goes: over the cable when the handheld is on it and nothing speaks against it.</summary>
[Collection("dashboard")]
public class ChangeRouterTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private const string Ps = "/mnt/mmc/ROMS/PS";
    private const string Config = "/mnt/mmc/ROMS/PS/a.cfg";
    private const string SystemConfig = "/opt/muos/share/info/config/a.cfg";
    private const string Gone = "The handheld is no longer on the USB cable. Plan it again.";
    private const string OtherModel = "the device on the cable is a RG35XX-H, not this handheld";
    private static readonly DevicePath ConfigPath = DevicePath.Of("mmc", "ROMS/PS/a.cfg");
    private static readonly DevicePath SystemPath = DevicePath.Of("system", "share/info/config/a.cfg");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-router").FullName;
    private readonly ContainerUsb _usb = new(dashboard);
    // Gets no answer, as with Wi-Fi off.
    private readonly DashboardClient _silent = new(dashboard.BaseUrl, new DroppingHandler(_ => true));
    // Answers, and is never unlocked: nothing can be written through it.
    private readonly DashboardClient _locked = new(dashboard.BaseUrl);
    private BackupStore _store = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _store = new BackupStore(_pc, TimeProvider.System);
        await Card(Config, "a=1");
    }

    public async ValueTask DisposeAsync()
    {
        _silent.Dispose();
        _locked.Dispose();
        await dashboard.ResetCardsAsync();
        Directory.Delete(_pc, recursive: true);
    }

    private Task Card(string path, string text) => dashboard.WriteFileAsync(path, Encoding.UTF8.GetBytes(text));

    private async Task<string?> OnCard(string path) =>
        await dashboard.ReadFileAsync(path) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    private ChangeRouter Router(DashboardClient client)
    {
        var wifi = Parts.Wifi(client);
        return new ChangeRouter(
            new Cable(_usb, client, wifi), client, wifi, _store, new DeviceWriter(client, _store));
    }

    private CableReaders Readers(DashboardClient client)
    {
        var wifi = Parts.Wifi(client);
        return new CableReaders(new Cable(_usb, client, wifi), client, wifi);
    }

    private PendingChanges Changes(DashboardClient client) => new(TimeProvider.System, Router(client), Readers(client));

    private Task<PlannedChange> PlanEditAsync(DashboardClient client, PendingChanges changes, DevicePath? file = null) =>
        new EditPlanner(Readers(client), Parts.Menus(client), changes)
            .PlanAsync(file ?? ConfigPath, [new Replacement("a=1", "a=2")], Ct);

    private async Task<(bool OverUsb, string? WhyNotUsb)> ChooseAsync(
        DashboardClient client, bool readOverUsb, params DevicePath[] footprint)
    {
        var route = await Router(client).ChooseAsync(footprint, readOverUsb, Ct);
        await route.Writer.DisposeAsync();
        return (route.OverUsb, route.WhyNotUsb);
    }

    private static Task<AnbernicException> Fails(Func<Task> act) => Assert.ThrowsAsync<AnbernicException>(act);

    private void ListAs(string name, Func<UsbEntry, UsbEntry> changed) =>
        _usb.Listed = (_, entries) => [.. entries.Select(entry => entry.Name == name ? changed(entry) : entry)];

    [Fact]
    public async Task Installing_needs_neither_Wi_Fi_nor_the_code()
    {
        await Card($"{Ps}/x.chd", "x");
        var layout = new CardLayout();
        // The list of systems, as kept from the last time Wi-Fi answered.
        await Parts.Catalogues(_locked, layout, _pc).CoresAsync(true, Ct);
        var game = Path.Combine(_pc, "Game.chd");
        await File.WriteAllTextAsync(game, "game", Ct);
        var changes = Changes(_silent);
        var planner = new InstallPlanner(Readers(_silent), layout, Parts.Catalogues(_silent, layout, _pc),
            new BiosInspector(layout), new DeviceWriter(_silent, _store), changes);

        var plan = await planner.PlanAsync(new InstallRequest("PS1", "Game", [game], null, null, false, []), Ct);
        var result = await changes.ApplyAsync(plan.Id, plan.Summary, null, Ct);

        Assert.Contains("expected way: USB cable, no code needed", plan.Details);
        Assert.EndsWith(
            " Done over the USB cable. Wi-Fi did not answer, so it was not checked that the files are as the cable " +
            "showed them.", result);
        Assert.Equal("game", await OnCard($"{Ps}/Game.chd"));
        Assert.Equal(0, _usb.Connections);
    }

    [Theory]
    [InlineData("unplugged", null)]
    [InlineData("model", OtherModel)]
    [InlineData("capacity", "the card on the cable is not the one the dashboard shows (mmc)")]
    [InlineData("card out", "the card on the cable is not the one the dashboard shows (sdcard)")]
    [InlineData("system", "the cable does not reach system")]
    [InlineData("fails", "the cable could not be used: The USB cable: it would not open")]
    public async Task Each_rule_sends_it_over_wifi(string rule, string? why)
    {
        var path = ConfigPath;
        switch (rule)
        {
            case "unplugged": _usb.Plugged = false; break;
            case "model": _usb.Model = "RG35XX-H"; break;
            case "capacity": _usb.CapacityOffset = 9 * 1024 * 1024; break;
            case "card out": _usb.SecondCard = false; break;
            case "system": path = SystemPath; break;
            case "fails": _usb.OpenFails = true; break;
        }

        var route = await ChooseAsync(_locked, false, path);

        Assert.Equal((false, why), route);
        Assert.Equal(0, _usb.Connections);
    }

    [Fact]
    public async Task Cards_a_few_megabytes_apart_are_the_same_card()
    {
        _usb.CapacityOffset = 7 * 1024 * 1024;

        Assert.Equal((true, null), await ChooseAsync(_locked, false, ConfigPath));
    }

    [Theory]
    [InlineData("MustardOS", "RG35XX-H", true)]
    [InlineData("Another", "RG40XX-H", false)]
    public async Task With_no_answer_the_maker_is_enough(string maker, string model, bool overUsb)
    {
        _usb.Manufacturer = maker;
        _usb.Model = model;

        var route = await ChooseAsync(_silent, false, ConfigPath);

        Assert.Equal((overUsb, overUsb ? null : $"the device on the cable is a {model}, not this handheld"), route);
        Assert.Equal(0, _usb.Connections);
    }

    [Fact]
    public async Task Pulled_after_planning_says_to_plan_again()
    {
        var changes = Changes(_locked);
        var plan = await PlanEditAsync(_locked, changes);
        _usb.Plugged = false;

        var error = await Fails(() => changes.ApplyAsync(plan.Id, plan.Summary, null, Ct));

        // Not a request for the code: the plan could not be checked over Wi-Fi anyway.
        Assert.Equal((ErrorKind.Unavailable, Gone), (error.Kind, error.Message));
        Assert.Equal("a=1", await OnCard(Config));
        Assert.Equal(0, _usb.Connections);
    }

    [Fact]
    public async Task Plugged_in_after_planning_needs_no_code()
    {
        _usb.Plugged = false;
        var changes = Changes(_locked);
        var plan = await PlanEditAsync(_locked, changes);
        _usb.Plugged = true;

        var result = await changes.ApplyAsync(plan.Id, plan.Summary, null, Ct);

        Assert.Contains("expected way: Wi-Fi", plan.Details);
        Assert.Equal("Saved mmc/ROMS/PS/a.cfg. Done over the USB cable.", result);
        Assert.Equal("a=2", await OnCard(Config));
        Assert.Equal(0, _usb.Connections);
    }

    [Fact]
    public async Task A_difference_between_the_two_stops_the_change()
    {
        var changes = Changes(_locked);
        var plan = await PlanEditAsync(_locked, changes);
        ListAs("a.cfg", entry => entry with { Bytes = entry.Bytes + 1 });

        var error = await Fails(() => changes.ApplyAsync(plan.Id, plan.Summary, null, Ct));

        Assert.Equal(
            (ErrorKind.Refused,
                "USB and Wi-Fi do not show mmc/ROMS/PS/a.cfg alike. Replug the cable, then plan it again."),
            (error.Kind, error.Message));
        Assert.Equal("a=1", await OnCard(Config));
        Assert.Equal(0, _usb.Connections);
    }

    [Theory]
    [InlineData("size")]
    [InlineData("only Wi-Fi shows it")]
    [InlineData("only the cable shows it")]
    [InlineData("a folder on one side")]
    public async Task A_plan_read_over_Wi_Fi_goes_over_Wi_Fi_when_the_two_differ(string difference)
    {
        var path = ConfigPath;
        switch (difference)
        {
            case "size": ListAs("a.cfg", entry => entry with { Bytes = entry.Bytes + 1 }); break;
            case "only Wi-Fi shows it": _usb.Lose(path); break;
            case "only the cable shows it":
                path = DevicePath.Of("mmc", "ROMS/PS/b.cfg");
                _usb.Listed = (_, entries) => [.. entries, new UsbEntry("b.cfg", false, 1, DateTimeOffset.UnixEpoch)];
                break;
            case "a folder on one side": ListAs("a.cfg", entry => entry with { IsDirectory = true }); break;
        }

        var route = await ChooseAsync(_locked, false, path);

        Assert.Equal((false, $"USB and Wi-Fi do not show {path} alike"), route);
        Assert.Equal(0, _usb.Connections);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_is_behind_a_link_is_left_to_Wi_Fi(bool readOverUsb)
    {
        await Card($"{Ps}/real/d.chd", "disc");
        await dashboard.ExecAsync($"ln -s real '{Ps}/linked'");
        var path = DevicePath.Of("mmc", "ROMS/PS/linked/d.chd");

        if (readOverUsb)
        {
            var error = await Fails(() => ChooseAsync(_locked, true, path));
            Assert.Equal(
                (ErrorKind.Refused,
                    "mmc/ROMS/PS/linked is a link, which only Wi-Fi can tell. Unplug the cable and plan it again."),
                (error.Kind, error.Message));
        }
        else
        {
            Assert.Equal((false, "mmc/ROMS/PS/linked is a link"), await ChooseAsync(_locked, false, path));
        }

        Assert.Equal(0, _usb.Connections);
    }

    [Fact]
    public async Task A_half_file_the_cable_cannot_see_is_not_a_difference()
    {
        const string part = "ROMS/PS/.anbernic-ffffffffffff-0.part";
        await Card($"/mnt/mmc/{part}", "cut");
        _usb.Lose(DevicePath.Of("mmc", part));

        var route = await ChooseAsync(_locked, false, DevicePath.Of("mmc", part), ConfigPath);

        Assert.Equal((true, null), route);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cable_that_fails_while_being_compared_is_not_used(bool readOverUsb)
    {
        const string why = "the cable could not be used: The cable came out";
        _usb.Before = (operation, _) =>
        {
            if (operation == "list") throw new AnbernicException(ErrorKind.Unavailable, "The cable came out.");
        };

        if (readOverUsb)
        {
            var error = await Fails(() => ChooseAsync(_locked, true, ConfigPath));
            Assert.Equal(
                (ErrorKind.Unavailable,
                    $"The plan was read over the USB cable, which cannot be used now: {why}. Plan it again."),
                (error.Kind, error.Message));
        }
        else
        {
            Assert.Equal((false, why), await ChooseAsync(_locked, false, ConfigPath));
        }

        Assert.Equal(0, _usb.Connections);
    }

    [Fact]
    public async Task Reading_goes_over_the_cable_when_it_may()
    {
        await using (var cable = await Readers(_locked).OpenAsync(Ct)) Assert.True(cable.OverUsb);
        // Closed, though it was never asked anything.
        Assert.Equal(0, _usb.Connections);
        await using (var asPlanned = await Readers(_locked).OpenAsync(overUsb: false, Ct))
            Assert.False(asPlanned.OverUsb);

        _usb.Model = "RG35XX-H";
        await using (var other = await Readers(_locked).OpenAsync(Ct)) Assert.False(other.OverUsb);
        var error = await Fails(() => Readers(_locked).OpenAsync(overUsb: true, Ct));

        Assert.Equal(
            (ErrorKind.Unavailable,
                $"The plan was read over the USB cable, which cannot be used now: {OtherModel}. Plan it again."),
            (error.Kind, error.Message));
        Assert.Equal(0, _usb.Connections);
    }

    // The cable reads a system file through the dashboard, so the plan does not hang on the cable.
    [Fact]
    public async Task A_change_off_the_cards_is_not_tied_to_the_cable()
    {
        var client = await dashboard.UnlockedClientAsync();
        await Card(SystemConfig, "a=1");
        var changes = Changes(client);
        var plan = await PlanEditAsync(client, changes, SystemPath);
        _usb.Plugged = false;

        var result = await changes.ApplyAsync(plan.Id, plan.Summary, null, Ct);

        Assert.Contains("expected way: Wi-Fi (not over USB: the cable does not reach system)", plan.Details);
        Assert.Equal("Saved system/share/info/config/a.cfg. Done over Wi-Fi.", result);
        Assert.Equal("a=2", await OnCard(SystemConfig));
    }
}
