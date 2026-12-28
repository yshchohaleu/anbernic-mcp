using System.ComponentModel;
using AnbernicMcp.Changes;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AnbernicMcp.Tools;

[McpServerToolType]
internal sealed class ChangeTools(PendingChanges changes)
{
    /// <summary>Passes progress on in the order it is reported. System.Progress may not keep the order.</summary>
    internal sealed class Forward(IProgress<ProgressNotificationValue> to) : IProgress<TransferProgress>
    {
        public void Report(TransferProgress value) => to.Report(new ProgressNotificationValue
        {
            Progress = value.Done,
            Total = value.Total,
            Message = value.Message,
        });
    }

    [McpServerTool(Name = "apply_change", Destructive = true)]
    // Makes Claude Code ask the person every time, whatever permission mode is on.
    [McpMeta("anthropic/requiresUserInteraction", true)]
    [Description("Carries out one change that a plan_ tool prepared. This is the only tool that writes to the " +
                 "handheld. Show the person the plan's details first, then pass its id and its summary unchanged.")]
    public Task<string> ApplyChange(
        [Description("The id the plan returned.")] string change_id,
        [Description("The summary the plan returned, exactly.")] string summary,
        IProgress<ProgressNotificationValue> progress,
        CancellationToken cancellationToken) => ToolRunner.RunAsync(
            () => changes.ApplyAsync(change_id, summary, new Forward(progress), cancellationToken));
}
