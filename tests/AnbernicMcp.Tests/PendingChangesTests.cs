using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Tests;

public class PendingChangesTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Stands in for the choice between the cable and Wi-Fi.</summary>
    private sealed class Router : IChangeRouter
    {
        public bool OverUsb { get; set; }
        public string? Why { get; set; }
        public bool Locked { get; set; }
        public bool WifiMissed { get; set; }
        public int Closed { get; set; }
        public IReadOnlyList<DevicePath> Asked { get; private set; } = [];
        public bool ReadOverUsb { get; private set; }

        public Task<Route> ChooseAsync(IReadOnlyList<DevicePath> footprint, bool readOverUsb, CancellationToken ct)
        {
            Asked = footprint;
            ReadOverUsb = readOverUsb;
            return Task.FromResult(new Route(new Writer(this), OverUsb, Why));
        }
    }

    private sealed class Writer(Router router) : IChangeWriter
    {
        public bool WifiMissed => router.WifiMissed;

        public IReadOnlyList<DevicePath> Leftovers => [];

        public Task EnsureReadyAsync(CancellationToken ct) => router.Locked
            ? throw new AnbernicException(ErrorKind.NeedsUnlock, "locked")
            : Task.CompletedTask;

        public Task CreateFolderAsync(DevicePath folder, CancellationToken ct) => throw new NotSupportedException();

        public Task ReplaceAsync(DevicePath file, byte[] content, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task StagedAsync(string changeId, IReadOnlyList<WriteItem> items,
            Func<CancellationToken, Task> beforeMoving, IProgress<TransferProgress>? progress, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task RemoveFilesAsync(IReadOnlyList<DevicePath> files, Action<DevicePath> deleted,
            ICollection<DevicePath> removed, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> RemoveEmptyFolderAsync(DevicePath folder, CancellationToken ct) =>
            throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            router.Closed++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Readers : ICardReaders
    {
        public List<bool> Opened { get; } = [];
        public int Closed { get; set; }

        public Task<ICardReader> OpenAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<ICardReader> OpenAsync(bool overUsb, CancellationToken ct)
        {
            Opened.Add(overUsb);
            return Task.FromResult<ICardReader>(new Reader(this, overUsb));
        }
    }

    private sealed class Reader(Readers readers, bool overUsb) : ICardReader
    {
        public bool OverUsb => overUsb;
        public Task<IReadOnlyList<string>> CardsAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<Listing?> BrowseAsync(DevicePath folder, CancellationToken ct) => throw new NotSupportedException();

        public Task<FileEntry?> FindAsync(DevicePath path, CancellationToken ct) => throw new NotSupportedException();
        public Task<int?> CountAsync(DevicePath folder, CancellationToken ct) => throw new NotSupportedException();

        public Task DownloadAsync(
            DevicePath file, Stream destination, CancellationToken ct, IProgress<long>? received = null) =>
            throw new NotSupportedException();

        public Task<byte[]> ReadStartAsync(DevicePath file, int maxBytes, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<byte[]> ReadTailAsync(DevicePath file, int maxBytes, CancellationToken ct) =>
            throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            readers.Closed++;
            return ValueTask.CompletedTask;
        }
    }

    private readonly Clock _clock = new();
    private readonly List<string> _calls = [];
    private readonly Router _router = new();

    private readonly Readers _readers = new();

    private PendingChanges Changes() => new(_clock, _router, _readers);

    private Task<PlannedChange> Plan(PendingChanges changes, Func<Task>? verify = null, Func<Task>? apply = null) =>
        changes.AddAsync("Install Crash", ["one file"], [DevicePath.Of("mmc", "a")], readOverUsb: false,
            async (_, _) =>
            {
                _calls.Add("verify");
                if (verify is not null) await verify();
            },
            async (_, _) =>
            {
                _calls.Add("apply");
                if (apply is not null) await apply();
                return "done";
            },
            Ct);

    private static Task<string> Apply(PendingChanges changes, PlannedChange change, string? summary = null) =>
        changes.ApplyAsync(change.Id, summary ?? change.Summary, null, Ct);

    private static async Task<ErrorKind> Fails(Func<Task> call) =>
        (await Assert.ThrowsAsync<AnbernicException>(call)).Kind;

    [Theory]
    [InlineData(false, false, "")]
    [InlineData(true, false, " Wi-Fi did not answer, so it was not checked that no game is running.")]
    [InlineData(true, true,
        " Wi-Fi did not answer, so it was not checked that no game is running or that the files are as the cable " +
        "showed them.")]
    public async Task What_could_not_be_checked_is_said_with_the_result(bool noGame, bool files, string said)
    {
        _router.OverUsb = true;
        _router.WifiMissed = files;
        var changes = Changes();
        var change = await changes.AddAsync("Edit a", [], [], readOverUsb: true,
            (context, _) =>
            {
                if (noGame) context.NotChecked.Add("that no game is running");
                return Task.CompletedTask;
            },
            (_, _) => Task.FromResult("Done."),
            Ct);

        Assert.Equal("Done. Done over the USB cable." + said, await Apply(changes, change));
    }

    [Fact]
    public async Task Applies_once()
    {
        var changes = Changes();
        var change = await Plan(changes);

        Assert.Equal("done Done over Wi-Fi.", await Apply(changes, change));
        Assert.Equal(ErrorKind.Refused, await Fails(() => Apply(changes, change)));

        Assert.Equal(["verify", "apply"], _calls);
    }

    [Fact]
    public async Task Summary_must_match_exactly()
    {
        var changes = Changes();
        var change = await Plan(changes);

        Assert.Equal(ErrorKind.Refused, await Fails(() => Apply(changes, change, change.Summary + " ")));

        Assert.Empty(_calls);
    }

    [Fact]
    public async Task An_unknown_id_is_refused()
    {
        var changes = Changes();

        Assert.Equal(ErrorKind.NotFound, await Fails(() => changes.ApplyAsync("0000", "Install Crash", null, Ct)));
    }

    [Fact]
    public async Task Expires_after_15_minutes()
    {
        var changes = Changes();
        var change = await Plan(changes);

        _clock.Now += TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1);

        Assert.Equal(ErrorKind.Refused, await Fails(() => Apply(changes, change)));
        Assert.Empty(_calls);
    }

    [Fact]
    public async Task Failed_verify_does_not_use_the_change_up()
    {
        var changes = Changes();
        var fail = true;
        var change = await Plan(changes, verify: () => fail
            ? throw new AnbernicException(ErrorKind.Refused, "a game is running")
            : Task.CompletedTask);

        Assert.Equal(ErrorKind.Refused, await Fails(() => Apply(changes, change)));
        fail = false;

        Assert.Equal("done Done over Wi-Fi.", await Apply(changes, change));
    }

    [Fact]
    public async Task Failed_apply_does_use_it_up()
    {
        var changes = Changes();
        var change = await Plan(changes, apply: () => throw new AnbernicException(ErrorKind.Unreachable, "gone"));

        Assert.Equal(ErrorKind.Unreachable, await Fails(() => Apply(changes, change)));
        Assert.Equal(ErrorKind.Refused, await Fails(() => Apply(changes, change)));

        Assert.Equal(["verify", "apply"], _calls);
    }

    [Fact]
    public async Task Locked_session_blocks_before_verify()
    {
        var changes = Changes();
        var change = await Plan(changes);
        _router.Locked = true;

        Assert.Equal(ErrorKind.NeedsUnlock, await Fails(() => Apply(changes, change)));
        Assert.Empty(_calls);

        _router.Locked = false;
        Assert.Equal("done Done over Wi-Fi.", await Apply(changes, change));
    }

    [Fact]
    public async Task Only_one_change_is_applied_at_a_time()
    {
        var changes = Changes();
        var release = new TaskCompletionSource();
        var slow = await Plan(changes, apply: () => release.Task);
        var other = await Plan(changes);

        var running = Apply(changes, slow);

        Assert.Equal(ErrorKind.Busy, await Fails(() => Apply(changes, other)));
        release.SetResult();
        await running;
        Assert.Equal("done Done over Wi-Fi.", await Apply(changes, other));
    }

    [Fact]
    public async Task The_plan_says_which_way_it_expects_to_go()
    {
        var changes = Changes();
        _router.OverUsb = true;
        Assert.Equal("expected way: USB cable, no code needed", (await Plan(changes)).Details[^1]);

        _router.OverUsb = false;
        Assert.Equal("expected way: Wi-Fi", (await Plan(changes)).Details[^1]);

        _router.Why = "the cable does not reach system";
        Assert.Equal("expected way: Wi-Fi (not over USB: the cable does not reach system)",
            (await Plan(changes)).Details[^1]);
    }

    [Fact]
    public async Task The_way_is_chosen_again_when_applying()
    {
        var changes = Changes();
        _router.OverUsb = true;
        var change = await Plan(changes);
        _router.OverUsb = false;
        _router.Locked = true;

        Assert.Equal(ErrorKind.NeedsUnlock, await Fails(() => Apply(changes, change)));
        Assert.Empty(_calls);
        Assert.Equal(["mmc/a"], _router.Asked.Select(path => path.ToString()));

        _router.Locked = false;
        Assert.Equal("done Done over Wi-Fi.", await Apply(changes, change));
    }

    [Fact]
    public async Task The_result_says_which_way_it_went()
    {
        var changes = Changes();
        _router.OverUsb = true;
        Assert.Equal("done Done over the USB cable.", await Apply(changes, await Plan(changes)));

        _router.OverUsb = false;
        _router.Why = "the card differs";
        Assert.Equal("done Done over Wi-Fi. Not over USB: the card differs.",
            await Apply(changes, await Plan(changes)));
    }

    [Fact]
    public async Task A_locked_handheld_on_the_cable_is_told_why_the_cable_was_not_used()
    {
        var changes = Changes();
        _router.Why = "the card differs";
        _router.Locked = true;
        var change = await Plan(changes);

        var refused = await Assert.ThrowsAsync<AnbernicException>(() => Apply(changes, change));

        Assert.Equal("locked Not over USB: the card differs.", refused.Message);
    }

    [Fact]
    public async Task A_failure_over_the_cable_says_so()
    {
        var changes = Changes();
        _router.OverUsb = true;
        var change = await Plan(changes,
            apply: () => throw new AnbernicException(ErrorKind.Unavailable, "It broke."));

        var failed = await Assert.ThrowsAsync<AnbernicException>(() => Apply(changes, change));

        Assert.Equal("It broke. It was being done over the USB cable.", failed.Message);
        Assert.Equal(ErrorKind.Unavailable, failed.Kind);
    }

    [Fact]
    public async Task The_writer_is_closed_after_planning_and_after_applying()
    {
        var changes = Changes();

        var change = await Plan(changes);
        Assert.Equal(1, _router.Closed);

        await Apply(changes, change);
        Assert.Equal(2, _router.Closed);
    }

    [Fact]
    public async Task A_plan_is_checked_with_the_way_it_was_read()
    {
        var changes = Changes();
        ApplyContext? verified = null, applied = null;
        var change = await changes.AddAsync("Edit a", [], [DevicePath.Of("mmc", "a")], readOverUsb: true,
            (context, _) =>
            {
                verified = context;
                return Task.CompletedTask;
            },
            (context, _) =>
            {
                applied = context;
                Assert.Equal(0, _readers.Closed);
                return Task.FromResult("done");
            },
            Ct);
        Assert.True(_router.ReadOverUsb);
        Assert.Empty(_readers.Opened);

        await Apply(changes, change);

        Assert.True(_router.ReadOverUsb);
        Assert.Equal([true], _readers.Opened);
        Assert.Same(verified!.Reader, applied!.Reader);
        Assert.True(applied.Reader.OverUsb);
        // How it is written is the router's say, not the reader's.
        Assert.False(applied.OverUsb);
        Assert.Equal(1, _readers.Closed);
    }

    [Fact]
    public void Clamp_gives_one_line_of_at_most_200()
    {
        var summary = PendingChanges.Clamp("Install " + new string('x', 400) + "\nsecond line");

        Assert.True(summary.Length <= 200);
        Assert.DoesNotContain('\n', summary);
        Assert.Equal("Edit a b", PendingChanges.Clamp("Edit a\u2028b"));
        Assert.Equal("Edit a b", PendingChanges.Clamp("Edit a\u202Eb"));
    }

    [Fact]
    public void Clamp_does_not_cut_a_character_in_half()
    {
        var summary = PendingChanges.Clamp(new string('x', 196) + "\U0001F3AE\U0001F3AE\U0001F3AE");

        Assert.True(summary.Length <= 200);
        Assert.Equal(summary, System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(summary)));
    }
}
