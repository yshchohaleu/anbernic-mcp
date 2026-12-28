using System.ComponentModel;
using AnbernicMcp.Games;
using ModelContextProtocol.Server;

namespace AnbernicMcp.Tools;

[McpServerToolType]
internal sealed class GameTools(GameCheck check)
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
}
