using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;

namespace AnbernicMcp.Changes;

/// <summary>Writes one file to the handheld, keeping a copy of whatever it replaces.</summary>
public sealed class DeviceWriter(DashboardClient client, BackupStore backups)
{
    public async Task ReplaceAsync(DevicePath file, byte[] content, CancellationToken ct)
    {
        if (await client.FindAsync(file, ct) is { } existing)
        {
            // Under the name it has on the card, which may differ in letter case.
            file = file.Parent!.Combine(existing.Name);
            await backups.KeepAsync(file, backups.NewReplacedFolder(), ct);
        }

        await client.UploadAsync(file, new MemoryStream(content), content.Length, null, ct);
    }
}
