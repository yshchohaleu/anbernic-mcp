using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Changes;

/// <summary>
/// Whether a game is running, which only the dashboard can tell. Over the cable it is asked when it answers, and
/// what it could not be asked is said.
/// </summary>
public sealed class Menus(DeviceState state, WifiCheck wifi)
{
    private const string Unchecked = "that no game is running";

    /// <summary>Throws unless the handheld is in its menus, as far as that can be seen.</summary>
    public async Task EnsureAsync(ApplyContext context, CancellationToken ct)
    {
        if (!context.OverUsb)
        {
            await state.EnsureInMenusAsync(ct);
            return;
        }

        var answer = await wifi.AskAsync(state.WhyNotInMenusAsync, ct);
        if (answer.No is { } why) throw new AnbernicException(ErrorKind.Refused, why);

        // A change may be checked twice. What counts is the last time, which is nearest to the writing.
        if (answer.Asked) context.NotChecked.Remove(Unchecked);
        else context.NotChecked.Add(Unchecked);
    }

    /// <summary>What a plan read this way has to say beforehand about that check.</summary>
    public async Task<IReadOnlyList<string>> PlanNotesAsync(bool readOverUsb, CancellationToken ct) =>
        readOverUsb && !await wifi.AnswersAsync(ct)
            ? ["Wi-Fi does not answer: it cannot be checked that no game is running"]
            : [];

    /// <summary>Whether a game is running, or null when that cannot be told.</summary>
    public async Task<bool?> GameRunningAsync(bool readOverUsb, CancellationToken ct)
    {
        if (!readOverUsb) return (await state.ReadAsync(ct)).Content is not null;

        var answer = await wifi.AskAsync(async token => (await state.ReadAsync(token)).Content?.Name, ct);
        return answer.Asked ? answer.No is not null : null;
    }
}
