using AnbernicMcp.Usb;

namespace AnbernicMcp.Tests;

/// <summary>A listing over the cable that can leave things out without saying so.</summary>
public class SteadyListingTests
{
    private int _reads;

    private static UsbEntry Entry(string name, long bytes = 1) =>
        new(name, IsDirectory: false, bytes, DateTimeOffset.UnixEpoch);

    // Each read gives the next of these, and the last one from then on.
    private Task<IReadOnlyList<UsbEntry>?> Read(params UsbEntry[]?[] listings) => SteadyListing.ReadAsync(
        "mmc/ROMS/PS",
        () => Task.FromResult<IReadOnlyList<UsbEntry>?>(listings[Math.Min(_reads++, listings.Length - 1)]));

    [Fact]
    public async Task Two_reads_that_agree_are_enough()
    {
        var listed = await Read([Entry("a"), Entry("b")]);

        Assert.Equal(["a", "b"], listed!.Select(entry => entry.Name));
        Assert.Equal(2, _reads);
    }

    [Fact]
    public async Task An_entry_left_out_once_is_not_lost()
    {
        var listed = await Read([Entry("a")], [Entry("a"), Entry("b")]);

        Assert.Equal(["a", "b"], listed!.Select(entry => entry.Name));
        Assert.Equal(3, _reads);
    }

    // A log or a save being written changes its size between the reads; it is still there.
    [Fact]
    public async Task A_size_that_changes_does_not_count()
    {
        var listed = await Read([Entry("a", 1)], [Entry("a", 2)]);

        Assert.Equal(2, Assert.Single(listed!).Bytes);
    }

    [Fact]
    public async Task A_folder_that_is_not_there_stays_so() => Assert.Null(await Read(new UsbEntry[]?[] { null }));

    [Fact]
    public async Task A_folder_never_listed_the_same_is_not_answered_for()
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => Read([Entry("a")], [Entry("b")], [Entry("a")], [Entry("b")], [Entry("a")]));

        Assert.Equal("The USB cable: mmc/ROMS/PS was listed differently each time.", error.Message);
        Assert.Equal(4, _reads);
    }
}
