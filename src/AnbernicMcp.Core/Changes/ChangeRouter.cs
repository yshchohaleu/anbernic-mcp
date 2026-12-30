using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;
using AnbernicMcp.Usb;

namespace AnbernicMcp.Changes;

/// <summary>
/// Sends a change over the cable when the handheld is on it, all of the change is on the cards, and the dashboard,
/// when it answers, shows the same files. Otherwise over Wi-Fi.
/// </summary>
public sealed class ChangeRouter(
    Cable cable, DashboardClient client, WifiCheck wifi, BackupStore backups, DeviceWriter dashboard) : IChangeRouter
{
    private readonly DashboardReader _dashboard = new(client);

    public async Task<Route> ChooseAsync(
        IReadOnlyList<DevicePath> footprint, bool readOverUsb, CancellationToken ct)
    {
        var (cards, whyNot) = await cable.OpenAsync(ct);
        var usable = cards is not null;
        (DevicePath Path, bool IsLink)? unlike = null;
        if (cards is not null)
        {
            var taken = false;
            try
            {
                if (footprint.FirstOrDefault(path => !OnCards(path)) is { } off)
                    whyNot = $"the cable does not reach {off.Root}";
                else if ((unlike = await UnlikeAsync(cards, footprint, ct)) is null)
                {
                    taken = true;
                    return new Route(new UsbWriter(cards, wifi, client, backups), OverUsb: true, WhyNotUsb: null);
                }
            }
            catch (AnbernicException e)
            {
                (usable, whyNot) = (false, Cable.Unusable(e));
            }
            finally
            {
                if (!taken) await cards.DisposeAsync();
            }
        }

        if (unlike is { } found)
        {
            if (readOverUsb)
                throw new AnbernicException(ErrorKind.Refused, found.IsLink
                    ? $"{found.Path} is a link, which only Wi-Fi can tell. Unplug the cable and plan it again."
                    : $"USB and Wi-Fi do not show {found.Path} alike. Replug the cable, then plan it again.");

            whyNot = found.IsLink ? $"{found.Path} is a link" : $"USB and Wi-Fi do not show {found.Path} alike";
        }

        // Said before anyone is asked for the code: what was read over the cable is not checked over Wi-Fi.
        if (!usable && readOverUsb && footprint.Any(OnCards)) throw Cable.PlanAgain(whyNot);

        return new Route(dashboard, OverUsb: false, whyNot);
    }

    private static bool OnCards(DevicePath path) => path.Root is "mmc" or "sdcard";

    /// <summary>
    /// The first path to be changed that the cable and the dashboard do not show alike, or that is a link or behind
    /// one. Null when there is none, and when the dashboard does not answer.
    /// </summary>
    private async Task<(DevicePath Path, bool IsLink)?> UnlikeAsync(
        IUsbCards cards, IReadOnlyList<DevicePath> footprint, CancellationToken ct)
    {
        if (!await wifi.AnswersAsync(ct)) return null;

        // Never disposed: the connection is the writer's to close.
        var usb = new UsbReader(_ => Task.FromResult<IUsbCards?>(cards), _dashboard, wifi);
        // A half file is one the cable does not see. The writer deals with those.
        var paths = footprint.Where(path => !PartFile.Is(path.Name)).ToList();

        // The cable first and outside the question: what fails there is not Wi-Fi's silence.
        var onCable = new Dictionary<DevicePath, Listing?>();
        foreach (var folder in paths.Select(path => path.Parent!).Distinct())
            onCable[folder] = await usb.BrowseAsync(folder, ct);

        (DevicePath, bool)? unlike = null;
        await wifi.AskAsync(async limit =>
        {
            var listings = new Dictionary<DevicePath, Listing?>();

            async Task<FileEntry?> ShownAsync(DevicePath path)
            {
                var folder = path.Parent!;
                if (!listings.TryGetValue(folder, out var listing))
                    listings[folder] = listing = await _dashboard.BrowseAsync(folder, limit);
                return listing?.Find(path);
            }

            foreach (var path in paths)
            {
                // Only the dashboard tells a link, and what goes through one is changed somewhere else.
                for (var step = path; step.Relative.Length > 0; step = step.Parent!)
                    if (await ShownAsync(step) is { IsLink: true })
                    {
                        unlike = (step, true);
                        return "a link";
                    }

                var here = onCable[path.Parent!]?.Find(path);
                var there = await ShownAsync(path);
                if (here?.IsDirectory != there?.IsDirectory ||
                    (here is { IsDirectory: false } && here.Bytes != there!.Bytes))
                {
                    unlike = (path, false);
                    return "not alike";
                }
            }

            return null;
        }, ct);
        return unlike;
    }
}
