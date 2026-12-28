namespace AnbernicMcp.DashboardTests;

/// <summary>Counts what the client actually sends.</summary>
internal sealed class CountingHandler() : DelegatingHandler(new SocketsHttpHandler())
{
    public int Requests { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests++;
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>Stands in for Wi-Fi dropping at a chosen request.</summary>
internal sealed class DroppingHandler(Func<HttpRequestMessage, bool> drop) : DelegatingHandler(new SocketsHttpHandler())
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        drop(request)
            ? throw new HttpRequestException("The connection was lost.")
            : base.SendAsync(request, cancellationToken);
}
