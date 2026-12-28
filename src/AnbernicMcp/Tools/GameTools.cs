using System.ComponentModel;
using AnbernicMcp.Games;
using ModelContextProtocol.Server;

namespace AnbernicMcp.Tools;

[McpServerToolType]
internal sealed class GameTools(GameCheck check, InstallPlanner installer)
{
    [McpServerTool(Name = "check_game", ReadOnly = true)]
    [Description("What this handheld offers for a game: its system and BIOS status, matching PortMaster ports " +
                 "and whether they are installed, and free space. Use it first when asked whether a game will " +
                 "run or to install one. A missing BIOS does not always matter: many default cores need none.")]
    public Task<string> CheckGame(
        [Description("The game's title, or part of it.")] string title,
        [Description("Its console, such as PS1 or Mega CD, to get BIOS status.")] string? system = null,
        CancellationToken cancellationToken = default) => ToolRunner.RunAsync(async () =>
            ToolRunner.ToJson(await check.CheckAsync(title, system, cancellationToken)));

    [McpServerTool(Name = "plan_install", ReadOnly = true)]
    [Description("Prepares copying a game from this PC to the handheld and shows what will happen. Nothing is " +
                 "copied until apply_change. A .cue or .gdi brings its tracks; several discs get one playlist.")]
    public Task<string> PlanInstall(
        [Description("Console, such as PS1 or Mega CD.")] string system,
        [Description("Name of the game, used for the playlist.")] string title,
        [Description("Full paths of the game files on this PC, in disc order.")] string[] files,
        [Description("mmc (SD1) or sdcard (SD2), only to override the choice.")] string? card = null,
        [Description("ROMS folder name, only when the plan asks for one.")] string? folder = null,
        [Description("Replace files that are already there and different. Without it, a game file of the same " +
                     "size is taken to be installed; with it, contents are compared, which downloads them.")]
        bool overwrite = false,
        [Description("Full paths of BIOS files on this PC to add.")] string[]? bios_files = null,
        CancellationToken cancellationToken = default) => ToolRunner.RunAsync(async () =>
            ToolRunner.Planned(await installer.PlanAsync(
                new InstallRequest(system, title, files, card, folder, overwrite, bios_files ?? []),
                cancellationToken)));
}
