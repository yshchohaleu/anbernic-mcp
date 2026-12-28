using System.ComponentModel;
using AnbernicMcp.Saves;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AnbernicMcp.Tools;

[McpServerToolType]
internal sealed class SaveTools(SaveBackups saves)
{
    [McpServerTool(Name = "backup_saves", Destructive = false)]
    [Description("Copies the handheld's saves and save states to a new dated folder on this PC. Changes " +
                 "nothing on the handheld. Ports that save inside their own folder are not included.")]
    public Task<string> BackupSaves(
        IProgress<ProgressNotificationValue> progress,
        CancellationToken cancellationToken) => ToolRunner.RunAsync(async () =>
    {
        var backup = await saves.CreateAsync(new ChangeTools.Forward(progress), cancellationToken);
        return ToolRunner.ToJson(new
        {
            backup.Name,
            backup.Files,
            backup.Bytes,
            Warning = backup.GameWasRunning
                ? "A game was running, so its latest progress may be missing. Back up again after quitting it."
                : null,
        });
    });

    [McpServerTool(Name = "list_backups", ReadOnly = true)]
    [Description("Lists the save backups on this PC, newest first.")]
    public Task<string> ListBackups() => ToolRunner.RunAsync(
        () => Task.FromResult(ToolRunner.ToJson(new { Backups = saves.List() })));
}
