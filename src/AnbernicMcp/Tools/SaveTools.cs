using System.ComponentModel;
using AnbernicMcp.Changes;
using AnbernicMcp.Saves;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AnbernicMcp.Tools;

[McpServerToolType]
internal sealed class SaveTools(SaveBackups saves, Copies copies)
{
    [McpServerTool(Name = "backup_saves", Destructive = false)]
    [Description("Copies the handheld's saves and save states to a new dated folder on this PC. Changes " +
                 "nothing on the handheld. Ports that save inside their own folder are not included. A long copy " +
                 "goes on after this answers: then call check_copy until it says how it ended.")]
    public Task<string> BackupSaves(
        IProgress<ProgressNotificationValue> progress,
        CancellationToken cancellationToken) => ToolRunner.RunAsync(() => copies.RunAsync(
            Copies.NewId(), BackupAsync, new ChangeTools.Forward(progress), cancellationToken));

    private async Task<string> BackupAsync(IProgress<TransferProgress> progress, CancellationToken stop)
    {
        var backup = await saves.CreateAsync(progress, stop);
        return ToolRunner.ToJson(new
        {
            backup.Name,
            backup.Files,
            backup.Bytes,
            Warning = backup.GameWasRunning switch
            {
                true => "A game was running, so its latest progress may be missing. Back up again after quitting it.",
                null => "It could not be checked that no game was running, so its latest progress may be missing.",
                false => null,
            },
        });
    }

    [McpServerTool(Name = "list_backups", ReadOnly = true)]
    [Description("Lists the save backups on this PC, newest first.")]
    public Task<string> ListBackups() => ToolRunner.RunAsync(
        () => Task.FromResult(ToolRunner.ToJson(new { Backups = saves.List() })));

    [McpServerTool(Name = "plan_restore", ReadOnly = true)]
    [Description("Prepares putting saves from a backup back on the handheld and shows what would change. " +
                 "Nothing is written until apply_change. Only files that differ are written, and none are removed.")]
    public Task<string> PlanRestore(
        [Description("The backup's name, from list_backups.")] string backup,
        [Description("Restore only what is under this path, such as MUOS/pickles/sram.")] string? only = null,
        CancellationToken cancellationToken = default) => ToolRunner.RunAsync(async () =>
            ToolRunner.Planned(await saves.PlanRestoreAsync(backup, only, cancellationToken)));
}
