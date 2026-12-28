using System.ComponentModel;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using ModelContextProtocol.Server;

namespace AnbernicMcp.Tools;

[McpServerToolType]
internal sealed class FileTools(DashboardClient client, FileReader reader, EditPlanner editor)
{
    private const int MaxItems = 500;

    [McpServerTool(Name = "list_files", ReadOnly = true)]
    [Description("Lists a folder on the handheld with sizes, dates and free space.")]
    public Task<string> ListFiles(
        [Description("mmc (SD1), sdcard (SD2), usb, system or boot.")] string root,
        [Description("Folder below the root, such as ROMS/PS. Empty for the top.")] string path = "",
        CancellationToken cancellationToken = default) => ToolRunner.RunAsync(async () =>
    {
        var folder = DevicePath.Of(root, path);
        var listing = await client.BrowseAsync(folder, cancellationToken)
            ?? throw new AnbernicException(ErrorKind.NotFound, $"There is no folder {folder} on the handheld.");

        var items = listing.Items
            .OrderByDescending(item => item.IsDirectory)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return ToolRunner.ToJson(new
        {
            Folder = folder.ToString(),
            listing.FreeBytes,
            listing.TotalBytes,
            Count = items.Count,
            Shown = Math.Min(items.Count, MaxItems),
            Items = items.Take(MaxItems).Select(item => new
            {
                item.Name,
                Folder = item.IsDirectory,
                item.Bytes,
                Modified = item.Modified.ToString("yyyy-MM-dd HH:mm'Z'"),
            }),
        });
    });

    [McpServerTool(Name = "read_file", ReadOnly = true)]
    [Description("Reads a text file or the end of a log from the handheld, at most 100 KB. Passwords and " +
                 "tokens are shown as ********. Give tail_lines to read the last lines of a log.")]
    public Task<string> ReadFile(
        [Description("mmc (SD1), sdcard (SD2), usb, system or boot.")] string root,
        [Description("The file below the root.")] string path,
        [Description("Return only this many lines from the end.")] int? tail_lines = null,
        CancellationToken cancellationToken = default) => ToolRunner.RunAsync(async () =>
    {
        var file = DevicePath.Of(root, path);
        var content = await reader.ReadAsync(file, tail_lines, cancellationToken);
        var note = content.Truncated
            ? $", only the {(tail_lines is null ? "first" : "last")} 100 KB were read"
            : "";
        return $"{file} ({content.TotalBytes} bytes{note})\n\n{content.Text}";
    });

    [McpServerTool(Name = "plan_edit", ReadOnly = true)]
    [Description("Prepares a change to a text file and shows the diff. Nothing is written until apply_change. " +
                 "Each find must match exactly once. An empty find on a file that does not exist creates it, " +
                 "for example a per-game override. Passwords and tokens cannot be changed.")]
    public Task<string> PlanEdit(
        [Description("mmc (SD1), sdcard (SD2), usb or system.")] string root,
        [Description("The file below the root.")] string path,
        [Description("Exact text to find and what to put there, applied in order.")] Replacement[] replacements,
        CancellationToken cancellationToken) => ToolRunner.RunAsync(async () =>
            ToolRunner.Planned(await editor.PlanAsync(DevicePath.Of(root, path), replacements, cancellationToken)));
}
