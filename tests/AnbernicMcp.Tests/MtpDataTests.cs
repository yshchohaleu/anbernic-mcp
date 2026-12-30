using AnbernicMcp.Device;
using AnbernicMcp.Usb;

namespace AnbernicMcp.Tests;

public sealed class MtpDataTests
{
    // Both as a handheld answered them.
    private const string Info =
        "0100FFFF00300000B30B00000000000000000000000000000000000000000000000000000000B4000000000000000000000000000E" +
        "390037003900390035003300320042002E006A0073006F006E000000103200300032003600310032003300300054003100390031" +
        "00350035003400000010320030003200360031003200330030005400310039003100350035003400000000";

    private const string Storage =
        "030002000000008093550500000000806CF400000000000000400453004400310000001055004D0054005000520044005F0046" +
        "0046004600460030003000300031000000";

    [Fact]
    public void An_object_is_told_with_its_name_size_and_date()
    {
        var told = MtpData.ObjectInfo(Convert.FromHexString(Info));

        Assert.Equal(new MtpObject("9799532B.json", 2995, new DateTime(2026, 12, 30, 19, 15, 54)), told);
    }

    [Fact]
    public void A_size_of_four_gigabytes_or_more_is_not_told_with_the_object()
    {
        var data = Convert.FromHexString(Info);
        data.AsSpan(8, 4).Fill(0xFF);

        Assert.Null(MtpData.ObjectInfo(data).Bytes);
    }

    [Fact]
    public void The_free_room_of_a_card_is_told() =>
        Assert.Equal(4100751360, MtpData.FreeBytes(Convert.FromHexString(Storage)));

    [Theory]
    [InlineData("oD6", 0xD6u)]
    [InlineData("o1", 1u)]
    [InlineData("sFFFF0001", 0xFFFF0001u)]
    public void The_handhelds_number_is_in_Windows_name_for_an_object(string name, uint number) =>
        Assert.Equal(number, MtpData.Handle(name));

    [Theory]
    [InlineData("")]
    [InlineData("o")]
    [InlineData("DEVICE")]
    [InlineData("o-1")]
    public void Another_name_is_not_guessed_at(string name) =>
        Assert.Throws<AnbernicException>(() => MtpData.Handle(name));

    // Two pieces and part of a third, two pieces exactly, less than one, and nothing.
    [Theory]
    [InlineData(10)]
    [InlineData(8)]
    [InlineData(3)]
    [InlineData(0)]
    public void A_file_is_copied_to_where_the_handheld_says_it_ends(int length)
    {
        var file = Enumerable.Range(1, length).Select(value => (byte)value).ToArray();
        var copy = new MemoryStream();

        MtpData.CopyToEnd(at => [.. file.Skip((int)at).Take(4)], 4, copy);

        Assert.Equal(file, copy.ToArray());
    }
}
