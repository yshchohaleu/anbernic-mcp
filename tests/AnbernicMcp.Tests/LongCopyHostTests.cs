using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AnbernicMcp.Tests;

/// <summary>The server with a handheld that takes calls and never answers, so that a copy from it goes on.</summary>
public class LongCopyHostTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Connections wait in its queue, and nobody takes them.
    private readonly TcpListener _silent = new(IPAddress.Loopback, 0);
    private readonly string _backups = Directory.CreateTempSubdirectory("anbernic-long").FullName;
    private McpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _silent.Start();
        _client = await McpClient.CreateAsync(
            new StdioClientTransport(new StdioClientTransportOptions
            {
                Command = "dotnet",
                Arguments = [Path.Combine(AppContext.BaseDirectory, "AnbernicMcp.dll")],
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["ANBERNIC_URL"] = $"http://127.0.0.1:{((IPEndPoint)_silent.LocalEndpoint).Port}",
                    ["ANBERNIC_USB"] = "off",
                    ["ANBERNIC_BACKUP_DIR"] = _backups,
                    ["ANBERNIC_ANSWER_AFTER"] = "1",
                },
            }), cancellationToken: Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        _silent.Dispose();
        Directory.Delete(_backups, recursive: true);
    }

    private async Task<(bool Failed, string Text)> Call(string tool, Dictionary<string, object?>? arguments = null)
    {
        var result = await _client.CallToolAsync(tool, arguments, cancellationToken: Ct);
        return (result.IsError ?? false, ((TextContentBlock)result.Content[0]).Text);
    }

    [Fact]
    public async Task A_long_copy_is_answered_and_the_handheld_waits_for_it()
    {
        var started = await Call("backup_saves");

        Assert.False(started.Failed, started.Text);
        var id = Regex.Match(started.Text, "check_copy with id ([0-9a-f]+)").Groups[1].Value;
        Assert.NotEmpty(id);

        // Refused at once: behind the copy it would wait until the program gave it up and restarted the server.
        var meanwhile = await Call("list_files", new() { ["root"] = "mmc" });
        Assert.True(meanwhile.Failed);
        Assert.Contains($"check_copy with id {id}", meanwhile.Text);

        // What does not go to the handheld is still answered.
        Assert.False((await Call("list_backups")).Failed);

        var checkedOn = await Call("check_copy", new() { ["id"] = id });
        Assert.False(checkedOn.Failed, checkedOn.Text);
        Assert.StartsWith("Not finished", checkedOn.Text);

        var stopped = await Call("stop_copy", new() { ["id"] = id });
        Assert.False(stopped.Failed, stopped.Text);
        Assert.StartsWith("Stopped", stopped.Text);

        // A file copied to the PC goes on in the same way.
        var file = await Call("copy_file", new() { ["root"] = "mmc", ["path"] = "ROMS/PS/Game.bin" });
        Assert.False(file.Failed, file.Text);
        Assert.StartsWith("Not finished", file.Text);
        id = Regex.Match(file.Text, "check_copy with id ([0-9a-f]+)").Groups[1].Value;
        Assert.StartsWith("Stopped", (await Call("stop_copy", new() { ["id"] = id })).Text);

        // Open again: with nothing listening, the handheld is now simply unreachable.
        _silent.Stop();
        Assert.Contains("ANBERNIC_URL", (await Call("list_files", new() { ["root"] = "mmc" })).Text);
    }
}
