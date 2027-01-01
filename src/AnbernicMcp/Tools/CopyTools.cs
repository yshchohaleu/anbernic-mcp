using System.ComponentModel;
using AnbernicMcp.Changes;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AnbernicMcp.Tools;

/// <summary>For a copy that outlasted the call that started it.</summary>
[McpServerToolType]
internal sealed class CopyTools(Copies copies)
{
    [McpServerTool(Name = "check_copy", ReadOnly = true)]
    [Description("How a copy that apply_change, backup_saves or copy_file left going is doing. It waits a " +
                 "while for the copy to end before it answers: call it again, without pausing, until it says how " +
                 "the copy ended.")]
    public Task<string> CheckCopy(
        [Description("The id given when the copy was left going.")] string id,
        IProgress<ProgressNotificationValue> progress,
        CancellationToken cancellationToken) => ToolRunner.RunAsync(
            () => copies.CheckAsync(id, new ChangeTools.Forward(progress), cancellationToken));

    [McpServerTool(Name = "stop_copy", Destructive = false)]
    [Description("Stops a copy that apply_change, backup_saves or copy_file left going. Only when the " +
                 "person asks: unplugging the cable instead can crash the handheld. Files already being put in " +
                 "place are finished first.")]
    public Task<string> StopCopy(
        [Description("The id given when the copy was left going.")] string id,
        CancellationToken cancellationToken) => ToolRunner.RunAsync(() => copies.StopAsync(id, cancellationToken));
}
