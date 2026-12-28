using System.ComponentModel;
using System.Text.Json;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Screen;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AnbernicMcp.Tools;

[McpServerToolType]
internal sealed class DeviceTools(DashboardClient client, DeviceState state, CardLayout layout, ScreenCapture screen)
{
    [McpServerTool(Name = "device_status", ReadOnly = true)]
    [Description("The handheld's battery, storage, temperature, memory, versions, what is running now, " +
                 "and where saves and BIOS files live. Use it first, and whenever something fails.")]
    public Task<string> DeviceStatus(CancellationToken cancellationToken) => ToolRunner.RunAsync(async () =>
    {
        var auth = await client.GetAuthAsync(cancellationToken);
        var status = await state.ReadAsync(cancellationToken);
        var detail = await state.ReadDetailAsync(cancellationToken);
        var cards = await layout.GetCardsAsync(cancellationToken);
        var saves = await layout.LocateAsync("save", cancellationToken);
        var pickles = await layout.LocateAsync("pickles", cancellationToken);
        var bios = await layout.LocateAsync("bios", cancellationToken);

        var warnings = new List<string>();
        if (!auth.Required)
            warnings.Add("Authentication is turned off in the Web Dashboard: anyone on this network can change " +
                         "the handheld, and it refuses screenshots.");
        if (auth.ReadOnly)
            warnings.Add("The Web Dashboard is read-only: nothing on the handheld can be changed.");

        return ToolRunner.ToJson(new
        {
            status.Model,
            status.Version,
            status.Build,
            status.BatteryPercent,
            status.Charging,
            Screen = status.Process,
            RunningGame = status.Content?.Name,
            RunningSystem = status.Content?.System,
            auth.Unlocked,
            Cards = cards,
            SavesFolder = saves.ToString(),
            SettingsSavesFolder = pickles.ToString(),
            BiosFolder = bios.ToString(),
            status.Storage,
            Runtime = detail.TryGetProperty("runtime", out var runtime) ? runtime : default(JsonElement?),
            Warnings = warnings,
        });
    });

    [McpServerTool(Name = "unlock", Destructive = false)]
    [Description("Unlocks changes with the six digits shown under Web Dashboard Code on the handheld. " +
                 "Ask the person for them; never guess. They change every 30 seconds.")]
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
