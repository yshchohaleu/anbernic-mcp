using System.Text;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;
using AnbernicMcp.Usb;

namespace AnbernicMcp.Changes;

/// <summary>
/// The handheld on the USB cable, when the server may use it: a MustardOS device which, as far as the dashboard can
/// say, is the handheld it talks to.
/// </summary>
public sealed class Cable(IUsbHandheld usb, DashboardClient client, WifiCheck wifi)
{
    private const string Maker = "MustardOS";

    // The two sides count a card's size a little differently.
    private const long SameCard = 8 * 1024 * 1024;

    // Read without the code. The model in the status is a longer name that does not hold the one on the cable.
    private static readonly DevicePath BoardName = DevicePath.Of("system", "device/config/board/name");

    private readonly DashboardReader _dashboard = new(client);

    /// <summary>
    /// A connection, which the caller closes, or why there is none to use. Neither when nothing is on the cable.
    /// </summary>
    public async Task<(IUsbCards? Cards, string? WhyNot)> OpenAsync(CancellationToken ct)
    {
        IUsbCards? cards = null;
        var given = false;
        try
        {
            cards = await usb.OpenAsync(ct);
            if (cards is null) return (null, null);
            if (await WhyNotAsync(cards, ct) is { } why) return (null, why);

            given = true;
            return (cards, null);
        }
        catch (AnbernicException e)
        {
            return (null, Unusable(e));
        }
        finally
        {
            if (!given && cards is not null) await cards.DisposeAsync();
        }
    }

    internal static string Unusable(AnbernicException e) => $"the cable could not be used: {e.Message.TrimEnd('.')}";

    /// <summary>For a plan that was read over the cable, which can only be checked the same way.</summary>
    internal static AnbernicException PlanAgain(string? why) => new(ErrorKind.Unavailable, why is null
        ? "The handheld is no longer on the USB cable. Plan it again."
        : $"The plan was read over the USB cable, which cannot be used now: {why}. Plan it again.");

    // The cable is asked first and outside the questions: what fails there is not Wi-Fi's silence.
    private async Task<string?> WhyNotAsync(IUsbCards cards, CancellationToken ct)
    {
        var another = $"the device on the cable is a {cards.Model}, not this handheld";
        if (!cards.Manufacturer.Equals(Maker, StringComparison.OrdinalIgnoreCase)) return another;

        var model = cards.Model;
        var board = await wifi.AskAsync(async limit =>
        {
            var name = Encoding.UTF8.GetString(await client.ReadStartAsync(BoardName, 64, limit)).Trim();
            return name.Equals(model, StringComparison.OrdinalIgnoreCase) ? null : another;
        }, ct);
        if (board.No is not null) return board.No;

        (string Card, long? Bytes)[] plugged = [("mmc", cards.Capacity("mmc")), ("sdcard", cards.Capacity("sdcard"))];
        var sizes = await wifi.AskAsync(async limit =>
        {
            var shown = await _dashboard.CardsAsync(limit);
            foreach (var (card, bytes) in plugged)
            {
                var there = shown.Contains(card)
                    ? (await _dashboard.BrowseAsync(DevicePath.Of(card), limit))?.TotalBytes
                    : null;
                if (there is null != bytes is null || Math.Abs((there ?? 0) - (bytes ?? 0)) > SameCard)
                    return $"the card on the cable is not the one the dashboard shows ({card})";
            }

            return null;
        }, ct);
        return sizes.No;
    }
}
