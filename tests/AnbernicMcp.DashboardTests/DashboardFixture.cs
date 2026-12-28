using System.Text.Json;
using System.Text.RegularExpressions;
using AnbernicMcp.Dashboard;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace AnbernicMcp.DashboardTests;

[CollectionDefinition("dashboard")]
public sealed class DashboardCollection : ICollectionFixture<DashboardFixture>;

/// <summary>The real MustardOS dashboard server in a container, with a pretend pair of cards.</summary>
public sealed class DashboardFixture : IAsyncLifetime
{
    private IContainer _container = null!;
    private DashboardClient? _unlocked;

    public Uri BaseUrl { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(CommonDirectoryPath.GetGitDirectory(), "tests/dashboard")
            .WithDockerfile("Dockerfile")
            .WithName("anbernic-dashboard-test:latest")
            .WithCleanUp(false)
            .Build();
        await image.CreateAsync();

        _container = new ContainerBuilder(image)
            .WithPortBinding(80, true)
            // The dashboard lists a removable card only when it is a mount point.
            .WithCreateParameterModifier(parameters => parameters.HostConfig!.Tmpfs =
                new Dictionary<string, string> { ["/mnt/sdcard"] = "size=64m" })
            .WithWaitStrategy(Wait.ForUnixContainer()
                .UntilHttpRequestIsSucceeded(request => request.ForPort(80).ForPath("/api/auth")))
            .Build();
        await _container.StartAsync();
        BaseUrl = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(80)}/");
        await ResetCardsAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _unlocked?.Dispose();
        await _container.DisposeAsync();
    }

    public async Task<string> CurrentCodeAsync()
    {
        var output = await ExecAsync("/muweb --root /run/web --secret /run/fake/secret --show-code");
        return Regex.Match(output, @"\d{6}").Value;
    }

    /// <summary>A shared unlocked client; tests must not dispose it.</summary>
    public async Task<DashboardClient> UnlockedClientAsync()
    {
        _unlocked ??= new DashboardClient(BaseUrl);
        if (!(await _unlocked.GetAuthAsync(CancellationToken.None)).Unlocked)
            await _unlocked.UnlockAsync(await CurrentCodeAsync(), CancellationToken.None);
        return _unlocked;
    }

    public async Task<string> ExecAsync(string shell)
    {
        var result = await _container.ExecAsync(["sh", "-c", shell]);
        return result.ExitCode == 0
            ? result.Stdout
            : throw new InvalidOperationException($"'{shell}' failed with {result.ExitCode}: {result.Stderr}");
    }

    public async Task WriteFileAsync(string containerPath, byte[] content)
    {
        var path = Quote(containerPath);
        await ExecAsync($"mkdir -p \"$(dirname {path})\" && : > {path}");

        var base64 = Convert.ToBase64String(content);
        // In pieces, because one command-line argument is limited to 128 KB. 60000 is a multiple of 4.
        for (var start = 0; start < base64.Length; start += 60_000)
            await ExecAsync($"echo {base64.Substring(start, Math.Min(60_000, base64.Length - start))} | base64 -d >> {path}");
    }

    public async Task<byte[]?> ReadFileAsync(string containerPath)
    {
        var path = Quote(containerPath);
        var output = (await ExecAsync($"if [ -f {path} ]; then base64 -w0 {path}; else echo missing; fi")).Trim();
        return output == "missing" ? null : Convert.FromBase64String(output);
    }

    public Task ResetCardsAsync() => ExecAsync(
        "find /mnt/mmc /mnt/sdcard /mnt/boot /opt/muos/share/info/config -mindepth 1 -delete && " +
        "cp -a /opt/seed/mnt/. /mnt/ && mkdir -p /mnt/mmc/ROMS && " +
        "rm -f /run/fake/hidden /run/fake/frozen /run/fake/content.json && echo muxfrontend > /run/fake/process");

    public Task SetRunningAsync(string process, string? contentName = null)
    {
        var content = contentName is null
            ? "rm -f /run/fake/content.json"
            : $"printf '%s' {Quote(JsonSerializer.Serialize(new { name = contentName, system = "Test", core = "test" }))} > /run/fake/content.json";
        return ExecAsync($"{content}; echo {Quote(process)} > /run/fake/process");
    }

    private static string Quote(string value) => $"'{value.Replace("'", "'\\''")}'";
}
