using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;

namespace AnbernicMcp.Reading;

/// <summary>Reads over the cable when the handheld is on it and may be used, else over the dashboard.</summary>
public sealed class CableReaders(Cable cable, DashboardClient client, WifiCheck wifi) : ICardReaders
{
    private readonly DashboardReader _dashboard = new(client);

    public async Task<ICardReader> OpenAsync(CancellationToken ct) =>
        (await cable.OpenAsync(ct)).Cards is { } cards ? new UsbReader(cards, _dashboard, wifi) : _dashboard;

    public async Task<ICardReader> OpenAsync(bool overUsb, CancellationToken ct)
    {
        if (!overUsb) return _dashboard;

        var (cards, whyNot) = await cable.OpenAsync(ct);
        return cards is not null ? new UsbReader(cards, _dashboard, wifi) : throw Cable.PlanAgain(whyNot);
    }
}
