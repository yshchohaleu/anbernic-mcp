using AnbernicMcp.Games;

namespace AnbernicMcp.Tests;

public sealed class DiscSetTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("anbernic-disc").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string name, string text = "x")
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Cue_pulls_in_its_tracks()
    {
        var first = Write("Game (Track 1).bin");
        var second = Write("track2.bin");
        var cue = Write("Game.cue", """
            FILE "Game (Track 1).bin" BINARY
              TRACK 01 MODE2/2352
                INDEX 01 00:00:00
            FILE track2.bin BINARY
              TRACK 02 AUDIO
                INDEX 01 00:00:00
            """);

        Assert.Equal([first, second], DiscSet.TrackFiles(cue).Select(track => track.Path));
    }

    [Fact]
    public void Gdi_pulls_in_its_tracks()
    {
        var first = Write("track 01.bin");
        var second = Write("track02.raw");
        var gdi = Write("Game.gdi", "2\n1 0 4 2352 \"track 01.bin\" 0\n2 600 0 2352 track02.raw 0\n");

        Assert.Equal([first, second], DiscSet.TrackFiles(gdi).Select(track => track.Path));
    }

    [Fact]
    public void Other_files_have_no_tracks() => Assert.Empty(DiscSet.TrackFiles(Write("Game.chd")));

    [Fact]
    public void Missing_track_names_it()
    {
        var cue = Write("Game.cue", "FILE \"Gone (Track 1).bin\" BINARY\n");

        var error = Assert.Throws<AnbernicException>(() => DiscSet.TrackFiles(cue));

        Assert.Equal(ErrorKind.NotFound, error.Kind);
        Assert.Contains("Gone (Track 1).bin", error.Message);
    }

    [Fact]
    public void A_track_is_found_whatever_its_letter_case()
    {
        Write("game (track 1).bin");
        var cue = Write("Game.cue", "FILE \"GAME (Track 1).BIN\" BINARY\n");

        var track = Assert.Single(DiscSet.TrackFiles(cue));

        Assert.Equal("GAME (Track 1).BIN", track.Name);
        Assert.True(File.Exists(track.Path));
    }

    [Fact]
    public void An_exact_name_wins()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has one file where names differ only in case.");
        Write("Track.bin");
        var exact = Write("track.bin");
        var cue = Write("Game.cue", "FILE \"track.bin\" BINARY\n");

        Assert.Equal(exact, Assert.Single(DiscSet.TrackFiles(cue)).Path);
    }

    [Fact]
    public void Names_differing_only_in_case_are_refused()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has one file where names differ only in case.");
        Write("Track.bin");
        Write("TRACK.bin");
        var cue = Write("Game.cue", "FILE \"track.bin\" BINARY\n");

        var error = Assert.Throws<AnbernicException>(() => DiscSet.TrackFiles(cue));

        Assert.Equal(ErrorKind.Invalid, error.Kind);
    }

    [Theory]
    [InlineData("FILE \"..\\secret.bin\" BINARY")]
    [InlineData("FILE \"C:\\Windows\\win.ini\" BINARY")]
    [InlineData("REM nothing here")]
    public void A_cue_may_only_name_files_beside_it(string line)
    {
        var cue = Write("Game.cue", line + "\n");

        var error = Assert.Throws<AnbernicException>(() => DiscSet.TrackFiles(cue));

        Assert.Equal(ErrorKind.Invalid, error.Kind);
    }

    [Fact]
    public void One_disc_has_no_playlist() => Assert.Null(DiscSet.Playlist(["a.chd"]));

    [Fact]
    public void Two_discs_list_in_given_order() =>
        Assert.Equal("b.chd\na.chd\n", DiscSet.Playlist(["b.chd", "a.chd"]));

    [Theory]
    [InlineData("game.cue|game.sbi", "game.cue")]
    [InlineData("g.ccd|g.img|g.sub", "g.ccd")]
    [InlineData("rom.sfc|fix.ips", "")]
    [InlineData("Crash.m3u|a.chd|b.chd", "a.chd|b.chd")]
    [InlineData("d2.chd|d1.CHD", "d2.chd|d1.CHD")]
    [InlineData("disc1.cue|disc2.chd", "disc1.cue|disc2.chd")]
    [InlineData("disk1.adf|disk2.adf", "disk1.adf|disk2.adf")]
    [InlineData("disc1.bin|disc2.bin", "disc1.bin|disc2.bin")]
    public void Only_disc_images_are_discs(string given, string discs) =>
        Assert.Equal(discs, string.Join('|', DiscSet.Discs(given.Split('|'))));
}
