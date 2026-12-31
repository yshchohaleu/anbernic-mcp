using AnbernicMcp.Changes;
using Microsoft.Extensions.DependencyInjection;

namespace AnbernicMcp;

/// <summary>
/// Refuses, while a copy goes on, whatever would go to the handheld. Over the cable such a call would wait behind the
/// copy, outlast the time the program gives a call, and get the server restarted, which stops the copy.
/// </summary>
internal static class CopyGuard
{
    // What asks about the copy, stays on the PC, or goes over Wi-Fi only.
    private static readonly HashSet<string> Beside =
        ["check_copy", "stop_copy", "list_backups", "see_screen", "unlock"];

    public static IMcpServerBuilder WithCopyGuard(this IMcpServerBuilder server) => server.WithRequestFilters(
        filters => filters.AddCallToolFilter(next => async (request, ct) =>
        {
            var copies = request.Services!.GetRequiredService<Copies>();
            if (!Beside.Contains(request.Params?.Name ?? ""))
                await ToolRunner.RunAsync(() =>
                {
                    copies.EnsureNoneRunning();
                    return Task.FromResult(true);
                });

            return await next(request, ct);
        }));
}
