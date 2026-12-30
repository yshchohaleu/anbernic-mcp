using AnbernicMcp.Usb;

namespace AnbernicMcp.Tests;

/// <summary>Planning and applying hold the cable twice at once: closing one must not cut the other.</summary>
public class SharedConnectionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly List<object> _closed = [];
    private int _opened;

    private SharedConnection<object> Shared() => new(connection =>
    {
        _closed.Add(connection);
        return Task.CompletedTask;
    });

    private Task<object?> Open()
    {
        _opened++;
        return Task.FromResult<object?>(new object());
    }

    [Fact]
    public async Task One_connection_serves_all_who_hold_it_and_closes_after_the_last()
    {
        var shared = Shared();
        var first = await shared.TakeAsync(Open, Ct);
        var second = await shared.TakeAsync(Open, Ct);

        Assert.Same(first!.Value, second!.Value);
        Assert.Equal(1, _opened);

        // Letting go twice counts once.
        await first.DisposeAsync();
        await first.DisposeAsync();
        Assert.Empty(_closed);

        await second.DisposeAsync();
        Assert.Same(second.Value, Assert.Single(_closed));

        await using var next = await shared.TakeAsync(Open, Ct);
        Assert.Equal(2, _opened);
    }

    [Fact]
    public async Task With_nothing_to_connect_to_nothing_is_held()
    {
        var shared = Shared();

        Assert.Null(await shared.TakeAsync(() => Task.FromResult<object?>(null), Ct));
        await using (var held = await shared.TakeAsync(Open, Ct)) Assert.NotNull(held);

        Assert.Single(_closed);
    }
}
