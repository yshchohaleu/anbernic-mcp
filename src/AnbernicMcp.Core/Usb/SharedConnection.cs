namespace AnbernicMcp.Usb;

/// <summary>
/// One connection shared by all who hold it at the same time, opened by the first and closed when the last lets go.
/// </summary>
public sealed class SharedConnection<T>(Func<T, Task> close) where T : class
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private T? _value;
    private int _holders;

    /// <summary>A hold on the connection, or null when <paramref name="open"/> finds nothing to connect to.</summary>
    public async Task<Held?> TakeAsync(Func<Task<T?>> open, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _value ??= await open();
            if (_value is null) return null;

            _holders++;
            return new Held(this, _value);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task LetGoAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (--_holders > 0) return;

            var value = _value!;
            _value = null;
            await close(value);
        }
        finally
        {
            _gate.Release();
        }
    }

    public sealed class Held : IAsyncDisposable
    {
        private SharedConnection<T>? _shared;

        internal Held(SharedConnection<T> shared, T value)
        {
            _shared = shared;
            Value = value;
        }

        public T Value { get; }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _shared, null) is { } shared) await shared.LetGoAsync();
        }
    }
}
