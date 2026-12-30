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

/// <summary>Everything that looks at a card does so through a reader it opens, and closes, for that one call.</summary>
[Collection("dashboard")]
public class ReadingTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private const string Ini = "/mnt/mmc/MUOS/pickles/settings/example.ini";
    private const string Save = "/mnt/mmc/MUOS/save/file/a.srm";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-reading").FullName;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        await Card("/mnt/mmc/ROMS/PS/x.chd", "x");
        await Card("/mnt/mmc/MUOS/bios/scph101.bin", "a bios");
        await Card(Ini, "a = 1\n");
        await Card(Save, "save a");
        await Card("/mnt/mmc/MUOS/PortMaster/config/020_portmaster.source.json", """
            { "data": { "info": { "2048.zip": { "attr": { "title": "2048" }, "items": ["2048.sh"] } } } }
            """);
        await File.WriteAllTextAsync(Path.Combine(_pc, "d1.chd"), "first disc", Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await dashboard.ResetCardsAsync();
        Directory.Delete(_pc, recursive: true);
    }

    private Task Card(string path, string text) => dashboard.WriteFileAsync(path, Encoding.UTF8.GetBytes(text));

    private async Task<string?> OnCard(string path) =>
        await dashboard.ReadFileAsync(path) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    /// <summary>The dashboard's reader, passed off as the cable's, with every opening and closing counted.</summary>
    private sealed class Readers(DashboardClient client) : ICardReaders
    {
        public int Opened { get; private set; }
        public int Closed { get; private set; }

        public Task<ICardReader> OpenAsync(CancellationToken ct)
        {
            Opened++;
            return Task.FromResult<ICardReader>(new Reader(new DashboardReader(client), () => Closed++));
        }

        public Task<ICardReader> OpenAsync(bool overUsb, CancellationToken ct) => OpenAsync(ct);
    }

    /// <summary>Refuses to work once closed, as a connection over the cable would.</summary>
    private sealed class Reader(ICardReader inner, Action closed) : ICardReader
    {
        private bool _closed;

        private ICardReader Inner => _closed ? throw new ObjectDisposedException("The reader") : inner;

        public bool OverUsb => true;

        public Task<IReadOnlyList<string>> CardsAsync(CancellationToken ct) => Inner.CardsAsync(ct);

        public Task<Listing?> BrowseAsync(DevicePath folder, CancellationToken ct) => Inner.BrowseAsync(folder, ct);

        public Task<FileEntry?> FindAsync(DevicePath path, CancellationToken ct) => Inner.FindAsync(path, ct);

        public Task<int?> CountAsync(DevicePath folder, CancellationToken ct) => Inner.CountAsync(folder, ct);

        public Task DownloadAsync(
            DevicePath file, Stream destination, CancellationToken ct, IProgress<long>? received = null) =>
            Inner.DownloadAsync(file, destination, ct, received);

        public Task<byte[]> ReadStartAsync(DevicePath file, int maxBytes, CancellationToken ct) =>
            Inner.ReadStartAsync(file, maxBytes, ct);

        public Task<byte[]> ReadTailAsync(DevicePath file, int maxBytes, CancellationToken ct) =>
            Inner.ReadTailAsync(file, maxBytes, ct);

        public ValueTask DisposeAsync()
        {
            if (!_closed) closed();
            _closed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Router(DeviceWriter writer) : IChangeRouter
    {
        public List<bool> ReadOverUsb { get; } = [];

        public Task<Route> ChooseAsync(IReadOnlyList<DevicePath> footprint, bool readOverUsb, CancellationToken ct)
        {
            ReadOverUsb.Add(readOverUsb);
            return Task.FromResult(new Route(writer, OverUsb: false, WhyNotUsb: null));
        }
    }

    private sealed class NoInternet : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new InvalidOperationException("The server went to the internet.");
    }

    private sealed record Server(
        PendingChanges Changes, InstallPlanner Install, EditPlanner Edit, RemovalPlanner Remove, SaveBackups Saves,
        FileReader Files, GameCheck Check, Readers Readers, Router Router);

    /// <param name="client">What the server's classes talk to.</param>
    /// <param name="cards">What its readers talk to.</param>
    private Server Build(DashboardClient client, DashboardClient cards)
    {
        var time = TimeProvider.System;
        var backups = new BackupStore(Path.Combine(_pc, "backups"), time);
        var writer = new DeviceWriter(client, backups);
        var router = new Router(writer);
        var readers = new Readers(cards);
        var changes = new PendingChanges(time, router, readers);
        var layout = new CardLayout();
        var catalogues = Parts.Catalogues(client, layout, _pc);
        var inspector = new BiosInspector(layout);
        var state = new DeviceState(client, time);
        var menus = Parts.Menus(client);
        return new Server(
            changes,
            new InstallPlanner(readers, layout, catalogues, inspector, writer, changes),
            new EditPlanner(readers, menus, changes),
            new RemovalPlanner(readers, menus, backups, changes),
            new SaveBackups(readers, layout, menus, backups, changes, time),
            new FileReader(readers),
            new GameCheck(
                readers, state, Parts.Wifi(client), layout, catalogues, inspector,
                new PortCatalogue(new NoInternet())),
            readers, router);
    }

    private Task<PlannedChange> PlanInstall(Server server) => server.Install.PlanAsync(
        new InstallRequest("PS1", "Crash", [Path.Combine(_pc, "d1.chd")], "mmc", null, false, []), Ct);

    private static Task<PlannedChange> PlanEdit(Server server) => server.Edit.PlanAsync(
        DevicePath.Of("mmc", "MUOS/pickles/settings/example.ini"), [new Replacement("a = 1", "a = 2")], Ct);

    private static Task<PlannedChange> PlanRemoval(Server server) =>
        server.Remove.PlanAsync("mmc", ["ROMS/PS/x.chd"], keepCopy: true, Ct);

    [Fact]
    public async Task Card_files_are_read_only_through_the_reader()
    {
        using var noCardFiles = new DashboardClient(dashboard.BaseUrl,
            new DroppingHandler(request => request.RequestUri!.AbsolutePath.StartsWith("/api/files")));
        var server = Build(noCardFiles, await dashboard.UnlockedClientAsync());

        await PlanInstall(server);
        await PlanEdit(server);
        await PlanRemoval(server);
        var backup = await server.Saves.CreateAsync(null, Ct);
        await Card(Save, "a later save");
        await server.Saves.PlanRestoreAsync(backup.Name, null, Ct);
        var read = await server.Files.ReadAsync(DevicePath.Of("mmc", "MUOS/pickles/settings/example.ini"), null, Ct);
        var checkedGame = await server.Check.CheckAsync("2048", "PS1", Ct);

        Assert.Equal("a = 1\n", read.Text);
        Assert.Single(checkedGame.Ports);
        // Each plan says it was read over the cable, as its reader said.
        Assert.Equal([true, true, true, true], server.Router.ReadOverUsb);
        Assert.Equal(server.Readers.Opened, server.Readers.Closed);
        Assert.Equal(7, server.Readers.Opened);
    }

    [Fact]
    public async Task A_change_is_checked_and_made_with_a_reader_opened_for_it()
    {
        var client = await dashboard.UnlockedClientAsync();
        var server = Build(client, client);
        async Task Apply(PlannedChange change) =>
            await server.Changes.ApplyAsync(change.Id, change.Summary, null, Ct);

        await Apply(await PlanInstall(server));
        await Apply(await PlanEdit(server));
        await Apply(await PlanRemoval(server));
        var backup = await server.Saves.CreateAsync(null, Ct);
        await Card(Save, "a later save");
        await Apply(await server.Saves.PlanRestoreAsync(backup.Name, null, Ct));

        Assert.Equal("first disc", await OnCard("/mnt/mmc/ROMS/PS/d1.chd"));
        Assert.Equal("a = 2\n", await OnCard(Ini));
        Assert.Null(await OnCard("/mnt/mmc/ROMS/PS/x.chd"));
        Assert.Equal("save a", await OnCard(Save));
        Assert.Equal(server.Readers.Opened, server.Readers.Closed);
    }
}
