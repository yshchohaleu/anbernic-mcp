using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AnbernicMcp.Tests;

public class HostTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private McpClient _client = null!;

    public async ValueTask InitializeAsync() => _client = await McpClient.CreateAsync(
        new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = "dotnet",
            Arguments = [Path.Combine(AppContext.BaseDirectory, "AnbernicMcp.dll")],
            // Nothing listens on port 1: every call to the handheld fails the same way. The cable is off, so that
            // a handheld plugged into the PC the tests run on is left alone.
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["ANBERNIC_URL"] = "http://127.0.0.1:1", ["ANBERNIC_USB"] = "off",
            },
        }), cancellationToken: Ct);

    public async ValueTask DisposeAsync() => await _client.DisposeAsync();

    [Fact]
    public async Task Lists_the_first_three_tools()
    {
        var names = (await _client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name).ToList();

        Assert.Contains("device_status", names);
        Assert.Contains("unlock", names);
        Assert.Contains("list_files", names);
    }

    [Fact]
    public async Task Unreachable_handheld_is_a_readable_error()
    {
        var result = await _client.CallToolAsync("device_status", cancellationToken: Ct);

        Assert.True(result.IsError);
        Assert.Contains("ANBERNIC_URL", ((TextContentBlock)result.Content[0]).Text);
    }

    [Fact]
    public void Settings_have_the_documented_defaults()
    {
        var settings = Settings.FromEnvironment(_ => null);

        Assert.Equal(new Uri("http://muos.local"), settings.Url);
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AnbernicBackups"),
            settings.BackupDir);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("off", false)]
    [InlineData("OFF", false)]
    [InlineData("on", true)]
    public void The_cable_can_be_turned_off(string? given, bool expected) =>
        Assert.Equal(expected, Settings.FromEnvironment(name => name == "ANBERNIC_USB" ? given : null).UseUsb);

    // Well within the 3 minutes, and the 60 seconds, that programs give a call.
    [Theory]
    [InlineData(null, 45)]
    [InlineData("", 45)]
    [InlineData("150", 150)]
    public void How_long_a_call_waits_for_a_copy_can_be_set(string? given, int seconds) => Assert.Equal(
        TimeSpan.FromSeconds(seconds),
        Settings.FromEnvironment(name => name == "ANBERNIC_ANSWER_AFTER" ? given : null).AnswerAfter);

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("soon")]
    public void A_wait_that_is_no_number_of_seconds_is_refused(string given) => Assert.Contains(
        "ANBERNIC_ANSWER_AFTER",
        Assert.Throws<AnbernicException>(() =>
            Settings.FromEnvironment(name => name == "ANBERNIC_ANSWER_AFTER" ? given : null)).Message);

    // So that Claude does not ask for the code, or for Wi-Fi, before something needs it.
    [Theory]
    [InlineData("unlock", "Not needed while the handheld is on the USB cable: call apply_change first, and ask " +
                          "for the code only when it says the handheld is locked.")]
    [InlineData("list_files", "system, boot and usb need Wi-Fi")]
    [InlineData("read_file", "system, boot and usb need Wi-Fi")]
    [InlineData("copy_file", "system, boot and usb need Wi-Fi")]
    [InlineData("device_status", "what is running need Wi-Fi")]
    public async Task Tools_say_when_the_cable_is_enough(string name, string said)
    {
        var tool = (await _client.ListToolsAsync(cancellationToken: Ct)).Single(t => t.Name == name);

        Assert.Contains(said, tool.Description);
    }

    [Theory]
    [InlineData("192.168.1.5", "http://192.168.1.5/")]
    [InlineData("http://handheld.lan:8080", "http://handheld.lan:8080/")]
    public void The_address_may_be_given_without_http(string given, string expected)
    {
        var settings = Settings.FromEnvironment(name => name == "ANBERNIC_URL" ? given : null);

        Assert.Equal(expected, settings.Url.AbsoluteUri);
    }

    [Fact]
    public async Task Apply_change_always_asks_the_user()
    {
        var tool = (await _client.ListToolsAsync(cancellationToken: Ct)).Single(t => t.Name == "apply_change");

        Assert.True(tool.ProtocolTool.Meta!["anthropic/requiresUserInteraction"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Offers_exactly_the_tools_in_the_design()
    {
        var names = (await _client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name);

        Assert.Equal(
            ["apply_change", "backup_saves", "check_copy", "check_game", "copy_file", "device_status",
             "list_backups", "list_files", "plan_create_folder", "plan_edit", "plan_install", "plan_remove", "plan_restore",
             "read_file", "see_screen", "stop_copy", "unlock"],
            names.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Removal_keeps_a_copy_unless_told_otherwise()
    {
        var tool = (await _client.ListToolsAsync(cancellationToken: Ct)).Single(t => t.Name == "plan_remove");
        var keepCopy = tool.JsonSchema.GetProperty("properties").GetProperty("keep_copy");

        Assert.True(keepCopy.GetProperty("default").GetBoolean());
        Assert.DoesNotContain("keep_copy",
            tool.JsonSchema.GetProperty("required").EnumerateArray().Select(name => name.GetString()));
    }

    [Fact]
    public async Task Planning_a_removal_reaches_for_the_handheld()
    {
        var result = await _client.CallToolAsync("plan_remove",
            new Dictionary<string, object?> { ["root"] = "mmc", ["paths"] = new[] { "ROMS/PS/a.bin" } },
            cancellationToken: Ct);

        Assert.True(result.IsError);
        Assert.Contains("ANBERNIC_URL", ((TextContentBlock)result.Content[0]).Text);
    }

    [Fact]
    public async Task A_file_problem_on_the_PC_is_a_readable_error()
    {
        var backups = Directory.CreateTempSubdirectory("anbernic-host").FullName;
        try
        {
            var manifest = Path.Combine(backups, "saves", "2026-01-01_000000", "manifest.json");
            Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
            // Held open by another program.
            using var held = new FileStream(manifest, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            await using var client = await McpClient.CreateAsync(
                new StdioClientTransport(new StdioClientTransportOptions
                {
                    Command = "dotnet",
                    Arguments = [Path.Combine(AppContext.BaseDirectory, "AnbernicMcp.dll")],
                    EnvironmentVariables = new Dictionary<string, string?>
                    {
                        ["ANBERNIC_BACKUP_DIR"] = backups, ["ANBERNIC_USB"] = "off",
                    },
                }), cancellationToken: Ct);

            var result = await client.CallToolAsync("list_backups", cancellationToken: Ct);

            Assert.True(result.IsError);
            Assert.Contains("on this PC", ((TextContentBlock)result.Content[0]).Text);
        }
        finally
        {
            Directory.Delete(backups, recursive: true);
        }
    }
}
