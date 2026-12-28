using AnbernicMcp.Dashboard;

namespace AnbernicMcp.Screen;

internal sealed record ScreenReply(long Captured, string State);

/// <summary>A picture of the handheld's screen, taken by its dashboard.</summary>
public sealed class ScreenCapture(DashboardClient client, TimeProvider time)
{
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(1);

    /// <summary>Asks for a new picture and returns it as a PNG.</summary>
    public async Task<byte[]> CaptureAsync(CancellationToken ct)
    {
        try
        {
            // The answer describes the picture that was there before this request.
            var before = await client.PostForJsonAsync<ScreenReply>("api/screen", ct);
            var started = time.GetTimestamp();
            ScreenReply now;
            do
            {
                await Task.Delay(PollEvery, time, ct);
                now = await client.GetJsonAsync<ScreenReply>("api/screen", ct);
                if (now.State == "ok" && now.Captured > before.Captured)
                    return await client.GetBytesAsync("api/screen/image", ct);
            }
            while (time.GetElapsedTime(started) < GiveUpAfter);

            throw new AnbernicException(ErrorKind.Unavailable, now.State == "hidden"
                ? "The handheld withheld the picture because a private screen is open (the dashboard code, a " +
                  "password or a network setting). Ask the person to leave that screen, then try again."
                : "The handheld did not take a picture. Try again, or restart the Web Dashboard.");
        }
        catch (AnbernicException e) when (e.HttpStatus is 404 or 403)
        {
            throw new AnbernicException(ErrorKind.Unavailable, e.HttpStatus == 404
                ? "Screenshots are not available. Turn on Remote View in the handheld's Web Dashboard settings."
                : "Screenshots are not available. Turn on Authentication in the handheld's Web Dashboard settings.")
            { HttpStatus = e.HttpStatus };
        }
    }
}
