using System.Net.Http.Headers;
using AnbernicMcp.Device;

namespace AnbernicMcp.Dashboard;

public sealed record FileEntry(string Name, bool IsDirectory, bool IsLink, long Bytes, DateTimeOffset Modified);

public sealed record Listing(bool Protected, long TotalBytes, long FreeBytes, IReadOnlyList<FileEntry> Items)
{
    /// <summary>The entry a path in this folder names. Cards ignore letter case, so this does too on a card.</summary>
    public FileEntry? Find(DevicePath path) =>
        Items.FirstOrDefault(item => item.Name == path.Name)
        ?? (path.IsCard
            ? Items.FirstOrDefault(item => item.Name.Equals(path.Name, StringComparison.OrdinalIgnoreCase))
            : null);
}

internal sealed record SpaceReply(long Total, long Free);

internal sealed record ItemReply(string Name, bool Directory, bool Link, long Bytes, long Modified);

internal sealed record BrowseReply(bool Protected, SpaceReply Space, IReadOnlyList<ItemReply> Items);

public sealed partial class DashboardClient
{
    private const string Staging = "MUOS/anbernic-staging";
    private static readonly TimeSpan MoveTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The contents of a folder, or null when there is no such folder.</summary>
    public async Task<Listing?> BrowseAsync(DevicePath folder, CancellationToken ct)
    {
        BrowseReply reply;
        try
        {
            reply = await GetJsonAsync<BrowseReply>(Url("browse", folder), ct);
        }
        catch (AnbernicException e) when (e.HttpStatus == 404 || e.Message.Contains("not a folder"))
        {
            return null;
        }

        return new Listing(reply.Protected, reply.Space.Total, reply.Space.Free,
        [
            .. reply.Items.Select(item => new FileEntry(
                item.Name, item.Directory, item.Link, item.Bytes, DateTimeOffset.FromUnixTimeSeconds(item.Modified))),
        ]);
    }

    /// <summary>Downloads a whole file, reporting the bytes received so far.</summary>
    public Task DownloadAsync(
        DevicePath file, Stream destination, CancellationToken ct, IProgress<long>? received = null) =>
        ReceiveAsync(file, range: null, destination, ct, received);

    public Task<byte[]> ReadStartAsync(DevicePath file, int maxBytes, CancellationToken ct) =>
        ReadRangeAsync(file, new RangeHeaderValue(0, maxBytes - 1), ct);

    public Task<byte[]> ReadTailAsync(DevicePath file, int maxBytes, CancellationToken ct) =>
        ReadRangeAsync(file, new RangeHeaderValue(null, maxBytes), ct);

    public async Task UploadAsync(
        DevicePath file, Stream content, long length, IProgress<long>? sent, CancellationToken ct)
    {
        file.EnsureWritable();
        // The dashboard rejects an upload before reading it and drops the connection, so find out first.
        await EnsureUnlockedAsync(ct);

        using var stall = new StallTimer(ct);
        using var request = new HttpRequestMessage(HttpMethod.Put, Url("upload", file))
        {
            Content = new ProgressContent(content, length, sent, stall),
        };
        AddSystemHeader(request, file);
        try
        {
            using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, stall.Token);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw Unreachable(e);
        }
    }

    /// <summary>Moves within one storage, replacing a file already at the destination.</summary>
    public async Task MoveAsync(DevicePath from, DevicePath to, CancellationToken ct)
    {
        from.EnsureWritable();
        to.EnsureWritable();
        if (from.Root != to.Root)
            throw new AnbernicException(ErrorKind.Invalid, "Files can only be moved within one storage.");

        using var request = new HttpRequestMessage(HttpMethod.Post, Url("move", from))
        {
            Content = new StringContent(to.Relative),
        };
        AddSystemHeader(request, from);
        await SendWithinAsync(request, MoveTimeout, ct);
    }

    /// <summary>Makes a folder, with the ones missing above it.</summary>
    public async Task CreateFolderAsync(DevicePath folder, CancellationToken ct)
    {
        folder.EnsureWritable();

        using var request = new HttpRequestMessage(HttpMethod.Post, Url("mkdir", folder))
        {
            Content = new ByteArrayContent([]),
        };
        AddSystemHeader(request, folder);
        try
        {
            await SendWithinAsync(request, MoveTimeout, ct);
        }
        catch (AnbernicException e) when (e.HttpStatus == 409)
        {
            // What the dashboard says of this calls it busy.
            throw new AnbernicException(ErrorKind.Refused, $"{folder} is already on the handheld.", e)
            {
                HttpStatus = 409,
            };
        }
    }

    /// <summary>Removes the server's own staging folder and what is in it, without asking.</summary>
    public async Task RemoveStagingAsync(DevicePath folder, CancellationToken ct)
    {
        if (!folder.IsCard ||
            !(folder.Relative == Staging || folder.Relative.StartsWith(Staging + "/", StringComparison.Ordinal)))
            throw new AnbernicException(ErrorKind.Refused,
                $"Refusing to delete {folder}: only the server's own staging folder is removed this way.");
        folder.EnsureWritable();

        await DeleteAsync(folder, ct);
    }

    /// <summary>
    /// Removes one file of an approved removal. Hidden names are allowed: they go with a folder that was named.
    /// </summary>
    public Task RemoveFileAsync(DevicePath file, CancellationToken ct)
    {
        EnsureOnCard(file);
        return DeleteAsync(file, ct);
    }

    /// <summary>
    /// Removes a folder only once it is empty, because the dashboard would take everything in it with it.
    /// False when it still holds something.
    /// </summary>
    public async Task<bool> RemoveEmptyFolderAsync(DevicePath folder, CancellationToken ct)
    {
        EnsureOnCard(folder);
        if (folder.IsMainFolder)
            throw new AnbernicException(ErrorKind.Refused,
                $"Refusing to remove {folder}: it is one of the card's main folders.");

        if (await BrowseAsync(folder, ct) is not { } listing)
        {
            await EnsureCardThereAsync(folder.Root, ct);
            return true;
        }

        if (listing.Items.Count > 0) return false;

        await DeleteAsync(folder, ct);
        return true;
    }

    private static void EnsureOnCard(DevicePath path)
    {
        if (!path.IsCard || path.Relative.Length == 0)
            throw new AnbernicException(ErrorKind.Refused,
                $"Refusing to remove {path}: only what is on a card is removed.");
    }

    private async Task DeleteAsync(DevicePath path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, Url("remove", path));
        try
        {
            await SendWithinAsync(request, MoveTimeout, ct);
        }
        catch (AnbernicException e) when (e.HttpStatus == 404)
        {
            await EnsureCardThereAsync(path.Root, ct);
        }
    }

    /// <summary>"Not found" means gone only while the card itself is still there.</summary>
    internal async Task EnsureCardThereAsync(string card, CancellationToken ct)
    {
        if (await BrowseAsync(DevicePath.Of(card), ct) is null)
            throw new AnbernicException(ErrorKind.NotFound, $"The storage {card} is not available on the handheld.");
    }

    private static string Url(string action, DevicePath path)
    {
        var url = path.ToUrlPath();
        var slash = url.IndexOf('/');
        return $"api/files/{path.Root}/{action}{(slash < 0 ? "" : url[slash..])}";
    }

    private static void AddSystemHeader(HttpRequestMessage request, DevicePath path)
    {
        if (path.Root == "system") request.Headers.Add("X-muOS-System-Write", "confirm");
    }

    private async Task SendWithinAsync(HttpRequestMessage request, TimeSpan allowance, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(allowance);
        try
        {
            using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, limit.Token);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw Unreachable(e);
        }
    }

    private async Task<byte[]> ReadRangeAsync(DevicePath file, RangeHeaderValue range, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        try
        {
            await ReceiveAsync(file, range, buffer, ct);
        }
        catch (AnbernicException e) when (e.HttpStatus == 416)
        {
            // An empty file has no range to give.
        }

        return buffer.ToArray();
    }

    private async Task ReceiveAsync(
        DevicePath file, RangeHeaderValue? range, Stream destination, CancellationToken ct,
        IProgress<long>? received = null)
    {
        using var stall = new StallTimer(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("download", file));
        request.Headers.Range = range;
        try
        {
            using var response = await SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while (true)
            {
                // A reset connection shows as a plain IOException, which from a write would be a problem on the PC.
                try
                {
                    read = await source.ReadAsync(buffer, stall.Token);
                }
                catch (IOException e) when (!ct.IsCancellationRequested)
                {
                    throw Unreachable(e);
                }

                if (read == 0) break;

                await destination.WriteAsync(buffer.AsMemory(0, read), ct);
                total += read;
                stall.Reset();
                received?.Report(total);
            }

            if (response.Content.Headers.ContentLength is { } expected && total != expected)
                throw Unreachable(new IOException($"{file} arrived cut short."));
        }
        catch (Exception e) when (!ct.IsCancellationRequested &&
                                  e is OperationCanceledException or HttpRequestException or HttpIOException)
        {
            throw Unreachable(e);
        }
    }
}
