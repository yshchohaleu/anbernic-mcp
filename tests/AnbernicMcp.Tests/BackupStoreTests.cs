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
        var paths = BackupStore.PathsIn(_folder,
            [.. new[] { "d/a:b.srm", "d/a_b.srm", "d/A_B.srm", "d/x.partial", "d/x" }.Select(p => DevicePath.Of("usb", p))]);

        Assert.Equal(5, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.DoesNotContain(paths, p => paths.Contains(p + ".partial", StringComparer.OrdinalIgnoreCase));
        Assert.EndsWith(Path.Combine("usb", "d", "a_b.srm"), paths[0]);
        Assert.EndsWith(Path.Combine("usb", "d", "a_b (2).srm"), paths[1]);
    }

    [Theory]
    [InlineData("a:b.srm", "a_b.srm")]
    [InlineData("Who? \"x\" <y>|*.srm", "Who_ _x_ _y___.srm")]
    [InlineData("CON.srm", "_CON.srm")]
    [InlineData("dot.", "dot._")]
    public void A_copy_gets_the_same_name_on_every_PC(string given, string expected) =>
        Assert.Equal(expected, BackupStore.PcName(given));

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
    public void Room_is_known_for_a_folder_on_this_PC()
    {
        Assert.True(Store(_folder).FreeBytes() > 0);
        // As before the first copy, when the folder is not there yet.
        Assert.True(Store(Path.Combine(_folder, "not", "yet")).FreeBytes() > 0);
        Assert.Equal(7, Store(_folder, () => 7).FreeBytes());
    }

    [Fact]
    public void Room_is_not_known_for_a_network_share()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has share paths.");

        Assert.Null(Store(@"\\server\share\backups").FreeBytes());
    }

    [Fact]
    public void Room_is_measured_where_the_copies_go()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Windows measures the drive letter, which is the whole drive.");

        // /proc is a file system of its own with no room in it, unlike the root one.
        Assert.Equal(0, Store("/proc/no-such-folder").FreeBytes());
    }
}
