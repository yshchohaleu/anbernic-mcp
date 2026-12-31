using System.ComponentModel;
using AnbernicMcp.Changes;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AnbernicMcp.Tools;

[McpServerToolType]
internal sealed class ChangeTools(PendingChanges changes, Copies copies)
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
    [Description("Carries out one change that a plan_ tool prepared. This is the only tool that changes the " +
                 "handheld. Show the person the plan's details first, then pass its id and its summary unchanged. " +
                 "A long copy goes on after this answers: then call check_copy until it says how it ended.")]
    public Task<string> ApplyChange(
        [Description("The id the plan returned.")] string change_id,
        [Description("The summary the plan returned, exactly.")] string summary,
        IProgress<ProgressNotificationValue> progress,
        CancellationToken cancellationToken) => ToolRunner.RunAsync(
            () => copies.RunAsync(change_id,
                (report, stop) => changes.ApplyAsync(change_id, summary, report, stop),
                new Forward(progress), cancellationToken));
}
