using System.ComponentModel;
using AnbernicMcp.Changes;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using AnbernicMcp.Reading;
using AnbernicMcp.Removal;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AnbernicMcp.Tools;

[McpServerToolType]
internal sealed class FileTools(
    ICardReaders readers, FileReader reader, FileCopier copier, Copies copies, EditPlanner editor,
    FolderPlanner folders, RemovalPlanner remover)
{
    private const int MaxItems = 500;

    [McpServerTool(Name = "list_files", ReadOnly = true)]
    [Description("Lists a folder on the handheld with sizes, dates and free space. mmc and sdcard are read over " +
                 "the USB cable when the handheld is on it; system, boot and usb need Wi-Fi.")]
    public Task<string> ListFiles(
        [Description("mmc (SD1), sdcard (SD2), usb, system or boot.")] string root,
        [Description("Folder below the root, such as ROMS/PS. Empty for the top.")] string path = "",
        CancellationToken cancellationToken = default) => ToolRunner.RunAsync(async () =>
    {
        var folder = DevicePath.Of(root, path);
        await using var cards = await readers.OpenAsync(cancellationToken);
        var listing = await cards.BrowseAsync(folder, cancellationToken)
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
    [Description("Reads a text file or the end of a log from the handheld, at most 100 KB. Give " +
                 "tail_lines to read the last lines of a log. For a larger file, or one that is not text, use " +
                 "copy_file. mmc and sdcard are read over the USB cable when the handheld is on it; system, boot " +
                 "and usb need Wi-Fi.")]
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

    [McpServerTool(Name = "copy_file", Destructive = false)]
    [Description("Copies one file of any size and kind from the handheld to this PC, as it is. Changes nothing on " +
                 "the handheld, and never replaces a file on the PC. mmc and sdcard are read over the USB cable " +
                 "when the handheld is on it; system, boot and usb need Wi-Fi. A long copy goes on after this " +
                 "answers: then call check_copy until it says how it ended.")]
    public Task<string> CopyFile(
        [Description("mmc (SD1), sdcard (SD2), usb, system or boot.")] string root,
        [Description("The file below the root, such as ROMS/PS/Game.chd.")] string path,
        IProgress<ProgressNotificationValue> progress,
        [Description("Full path of the folder on this PC to copy it into, made when missing. Without it, a new " +
                     "dated folder among the backups.")]
        string? folder = null,
        CancellationToken cancellationToken = default) => ToolRunner.RunAsync(() => copies.RunAsync(
            Copies.NewId(),
            async (report, stop) => ToolRunner.ToJson(
                await copier.CopyAsync(DevicePath.Of(root, path), folder, report, stop)),
            new ChangeTools.Forward(progress), cancellationToken));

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

    [McpServerTool(Name = "plan_create_folder", ReadOnly = true)]
    [Description("Prepares making an empty folder, with any folders missing above it. Nothing is made until " +
                 "apply_change. Not needed before plan_install or plan_edit, which make the folders their files need.")]
    public Task<string> PlanCreateFolder(
        [Description("mmc (SD1), sdcard (SD2), usb or system.")] string root,
        [Description("The folder below the root, such as ROMS/PS/Homebrew.")] string path,
        CancellationToken cancellationToken) => ToolRunner.RunAsync(async () =>
            ToolRunner.Planned(await folders.PlanAsync(root, path, cancellationToken)));

    [McpServerTool(Name = "plan_remove", ReadOnly = true)]
    [Description("Prepares removing files or folders from a card and shows everything that would go. Nothing is " +
                 "removed until apply_change. A copy is kept on this PC unless keep_copy is false; pass false only " +
                 "when the person asks for that. A game can be several files: list its folder first and name them " +
                 "all. Saves stay unless you name them.")]
    public Task<string> PlanRemove(
        [Description("mmc (SD1), sdcard (SD2) or usb.")] string root,
        [Description("Files and folders below the root, such as ROMS/PS/Game.m3u.")] string[] paths,
        [Description("Keep a copy on this PC of what is removed.")] bool keep_copy = true,
        CancellationToken cancellationToken = default) => ToolRunner.RunAsync(async () =>
            ToolRunner.Planned(await remover.PlanAsync(root, paths, keep_copy, cancellationToken)));
}
