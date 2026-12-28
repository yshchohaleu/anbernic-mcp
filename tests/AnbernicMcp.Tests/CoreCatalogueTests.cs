using AnbernicMcp.Games;

namespace AnbernicMcp.Tests;

public class CoreCatalogueTests
{
    // The shape of share/info/manifest/core.json on MustardOS 2606.0, cut down.
    private const string Json = """
        {
          "Sony PlayStation": {
            "name": "Sony PlayStation", "catalogue": "Sony PlayStation",
            "bios": [ { "file": "scph101.bin", "hash": "6E3735FF4C7DC899EE98981385F6F3D0" },
                      { "file": "nohash.bin", "hash": "" } ],
            "default": "pcsx rearmed", "friendly": ["ps", "ps1", "psx"],
            "libretro": { "pcsx rearmed": { "bios_required": 0 } }
          },
          "Sega Mega CD": {
            "friendly": ["segacd"], "default": "genesis plus gx",
            "libretro": { "genesis plus gx": { "bios_required": 1 } }
          },
          "Crisp Game Lib": { "catalogue": "Crisp Game Lib Portable", "default": "an external core" }
        }
        """;

    private readonly CoreCatalogue _cores = CoreCatalogue.Parse(Json);

    [Theory]
    [InlineData("PS 1", "Sony PlayStation")]
    [InlineData("sony playstation", "Sony PlayStation")]
    [InlineData("Sega-CD", "Sega Mega CD")]
    [InlineData("Crisp Game Lib Portable", "Crisp Game Lib")]
    public void Finds_a_system_by_alias(string asked, string name) => Assert.Equal(name, _cores.Find(asked)!.Name);

    [Fact]
    public void Unknown_system_is_null() => Assert.Null(_cores.Find("Amiga"));

    [Fact]
    public void Reads_bios_lists_and_what_the_default_core_needs()
    {
        var playStation = _cores.Find("ps")!;
        var megaCd = _cores.Find("segacd")!;

        Assert.Equal(["scph101.bin", "nohash.bin"], playStation.Bios.Select(bios => bios.File));
        Assert.Null(playStation.Bios[1].Md5);
        Assert.False(playStation.DefaultNeedsBios);
        Assert.True(megaCd.DefaultNeedsBios);
        Assert.Empty(megaCd.Bios);
        Assert.Equal(3, _cores.Systems.Count);
    }

    [Fact]
    public void Folders_map_to_systems()
    {
        var assigned = AssignMap.Parse("""{ "PS_1": "Sony PlayStation" }""");
        var guessed = AssignMap.From(_cores);

        Assert.Equal("Sony PlayStation", assigned.SystemFor("ps 1"));
        Assert.Null(assigned.SystemFor("segacd"));
        Assert.Equal("Sega Mega CD", guessed.SystemFor("Sega Mega CD"));
        Assert.Equal("Sony PlayStation", guessed.SystemFor("PSX"));
    }

    [Theory]
    [InlineData("6E3735FF4C7DC899EE98981385F6F3D0", "6e3735ff4c7dc899ee98981385f6f3d0", BiosState.Correct)]
    [InlineData("6E3735FF4C7DC899EE98981385F6F3D0", "00000000000000000000000000000000", BiosState.WrongHash)]
    [InlineData("6E3735FF4C7DC899EE98981385F6F3D0", null, BiosState.Missing)]
    [InlineData(null, "00000000000000000000000000000000", BiosState.PresentNoHash)]
    [InlineData(null, null, BiosState.Missing)]
    public void Hash_compare_ignores_case(string? expected, string? actual, BiosState state) =>
        Assert.Equal(state, BiosInspector.Judge(expected, actual));
}
