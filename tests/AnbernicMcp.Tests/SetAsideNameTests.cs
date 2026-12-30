using AnbernicMcp.Changes;
using AnbernicMcp.Device;

namespace AnbernicMcp.Tests;

/// <summary>The name a file is moved to while its replacement takes its place.</summary>
public class SetAsideNameTests
{
    private static string Aside(string folder, string name) =>
        PartFile.Aside(DevicePath.Of("mmc", $"{folder}/{name}"), "0123456789ab", 0).Relative;

    [Fact]
    public void It_keeps_the_name_the_file_had() =>
        Assert.Equal("ROMS/PS/.anbernic-0123456789ab-0-a.srm.old", Aside("ROMS/PS", "a.srm"));

    // The library takes a path of 255 characters at most, written as \SD1\ROMS\PS\name.
    [Fact]
    public void A_long_name_is_cut_to_fit_the_cable()
    {
        var aside = Aside("ROMS/PS", new string('n', 230) + ".srm");

        Assert.Equal("ROMS/PS/.anbernic-0123456789ab-0-" + new string('n', 213) + ".old", aside);
        Assert.Equal(255, @"\SD1\".Length + aside.Length);
    }

    [Fact]
    public void A_character_in_two_halves_is_not_split() => Assert.Equal(
        "ROMS/PS/.anbernic-0123456789ab-0-" + new string('n', 212) + ".old",
        Aside("ROMS/PS", new string('n', 212) + "\U0001F600.srm"));

    [Fact]
    public void A_folder_with_no_room_for_the_name_drops_it()
    {
        var folder = new string('f', 220);

        Assert.Equal($"{folder}/.anbernic-0123456789ab-0.old", Aside(folder, "a.srm"));
    }
}
