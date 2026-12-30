using System.ComponentModel;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Screen;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AnbernicMcp.Tools;

[McpServerToolType]
internal sealed class DeviceTools(DashboardClient client, DeviceOverviews overviews, ScreenCapture screen)
{
    [McpServerTool(Name = "device_status", ReadOnly = true)]
    [Description("The handheld's battery, storage, temperature, memory, versions, what is running now, " +
                 "and where saves and BIOS files live. Use it first, and whenever something fails. With the " +
                 "handheld on the USB cable it answers without Wi-Fi, but battery, temperature, memory, versions " +
                 "and what is running need Wi-Fi.")]
    public Task<string> DeviceStatus(CancellationToken cancellationToken) => ToolRunner.RunAsync(async () =>
        ToolRunner.ToJson(await overviews.ReadAsync(cancellationToken)));

    [McpServerTool(Name = "unlock", Destructive = false)]
    [Description("Unlocks changes with the six digits shown under Web Dashboard Code on the handheld. " +
                 "Ask the person for them; never guess. They change every 30 seconds. Not needed while the " +
                 "handheld is on the USB cable: call apply_change first, and ask for the code only when it says " +
                 "the handheld is locked.")]
    public Task<string> Unlock(
        [Description("The six digits shown on the handheld now.")] string code,
        CancellationToken cancellationToken) => ToolRunner.RunAsync(async () =>
    {
        await client.UnlockAsync(code, cancellationToken);
        return "Unlocked. The session ends after 30 minutes unused or when the dashboard restarts.";
    });

    [McpServerTool(Name = "see_screen", ReadOnly = true)]
    [Description("A screenshot of the handheld. Needs unlock. Use it to see what the person sees, such as an " +
                 "error message or whether a game appears in a menu.")]
    public Task<ImageContentBlock> SeeScreen(CancellationToken cancellationToken) => ToolRunner.RunAsync(async () =>
        ImageContentBlock.FromBytes(await screen.CaptureAsync(cancellationToken), "image/png"));
}
