using AnbernicMcp.Device;

namespace AnbernicMcp.Tests;

public class DevicePathTests
{
    [Theory]
    [InlineData("mmc", "../x")]
    [InlineData("mmc", "a/../b")]
    [InlineData("mmc", "/a")]
    [InlineData("mmc", "a\\b")]
    [InlineData("mmc", "a//b")]
    [InlineData("mmc", "a\nb")]
    [InlineData("nas", "a")]
    public void Of_rejects(string root, string relative) =>
        Assert.Equal(ErrorKind.Invalid,
            Assert.Throws<AnbernicException>(() => DevicePath.Of(root, relative)).Kind);

    [Theory]
    [InlineData("boot", "x")]
    [InlineData("system", "share/language/x.json")]
    [InlineData("system", "share/info/configx/a")]
    [InlineData("mmc", ".hidden")]
    [InlineData("mmc", "a/.b/c")]
    [InlineData("mmc", "")]
    public void EnsureWritable_rejects(string root, string relative) =>
        Assert.Equal(ErrorKind.Refused,
            Assert.Throws<AnbernicException>(() => DevicePath.Of(root, relative).EnsureWritable()).Kind);

    [Theory]
    [InlineData("mmc", "ROMS/PS/a.chd")]
    [InlineData("system", "share/info/config/retroarch.cfg")]
    public void EnsureWritable_allows(string root, string relative) =>
        DevicePath.Of(root, relative).EnsureWritable();

    [Fact]
    public void ToUrlPath_escapes_each_segment() =>
        Assert.Equal("mmc/ROMS/PS/Game%20%28Disc%201%29%20%232.chd",
            DevicePath.Of("mmc", "ROMS/PS/Game (Disc 1) #2.chd").ToUrlPath());

    [Theory]
    [InlineData("system", "share/info/config/a.cfg")]
    [InlineData("boot", "x")]
    [InlineData("mmc", "")]
    [InlineData("mmc", ".x")]
    [InlineData("mmc", "a/.b/c")]
    public void EnsureRemovable_refuses(string root, string relative) =>
        Assert.Equal(ErrorKind.Refused,
            Assert.Throws<AnbernicException>(() => DevicePath.Of(root, relative).EnsureRemovable()).Kind);

    [Theory]
    [InlineData("ROMS", true)]
    [InlineData("muos", true)]
    [InlineData("MUOS/save", true)]
    [InlineData("Muos/Bios", true)]
    [InlineData("ROMS/PS", false)]
    [InlineData("MUOS/save/file", false)]
    public void IsMainFolder_is_the_top_of_a_card_and_inside_MUOS(string relative, bool main) =>
        Assert.Equal(main, DevicePath.Of("mmc", relative).IsMainFolder);

    [Fact]
    public void Parts_of_a_path()
    {
        var path = DevicePath.Of("mmc", "ROMS").Combine("PS/a.chd");

        Assert.Equal("a.chd", path.Name);
        Assert.Equal("mmc/ROMS/PS", path.Parent!.ToString());
        Assert.Null(DevicePath.Of("mmc").Parent);
        Assert.True(path.IsCard);
        Assert.False(DevicePath.Of("system", "share").IsCard);
    }
}
