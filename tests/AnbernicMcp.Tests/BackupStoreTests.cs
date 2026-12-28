using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;

namespace AnbernicMcp.Tests;

public sealed class BackupStoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("anbernic-store").FullName;

    // Never called: nothing here reads the handheld.
    private readonly DashboardClient _client = new(new Uri("http://127.0.0.1:1"));

    public void Dispose()
    {
        _client.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private BackupStore Store(string folder, Func<long?>? freeBytes = null) =>
        new(folder, _client, TimeProvider.System, freeBytes);

    [Fact]
    public void Names_that_clash_on_the_PC_get_their_own_copies()
    {
        var paths = BackupStore.PathsIn(@"C:\k",
            [.. new[] { "d/a:b.srm", "d/a_b.srm", "d/A_B.srm", "d/x.partial", "d/x" }.Select(p => DevicePath.Of("usb", p))]);

        Assert.Equal(5, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.DoesNotContain(paths, p => paths.Contains(p + ".partial", StringComparer.OrdinalIgnoreCase));
        Assert.EndsWith(@"usb\d\a_b.srm", paths[0]);
        Assert.EndsWith(@"usb\d\a_b (2).srm", paths[1]);
    }

    [Fact]
    public void Each_removal_gets_its_own_folder()
    {
        var store = Store(_folder);

        var first = store.NewRemovedFolder();
        var second = store.NewRemovedFolder();

        Assert.NotEqual(first, second);
        Assert.All(new[] { first, second }, made =>
        {
            Assert.True(Directory.Exists(made));
            Assert.Equal(Path.Combine(_folder, "removed"), Path.GetDirectoryName(made));
        });
    }

    [Fact]
    public void Room_is_known_for_a_folder_on_a_drive_and_not_for_a_network_share()
    {
        Assert.True(Store(_folder).FreeBytes() > 0);
        Assert.Null(Store(@"\\server\share\backups").FreeBytes());
        Assert.Equal(7, Store(_folder, () => 7).FreeBytes());
    }
}
