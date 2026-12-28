using AnbernicMcp.Changes;

namespace AnbernicMcp.Tests;

public class PendingChangesTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Clock _clock = new();
    private readonly List<string> _calls = [];
    private bool _locked;

    private PendingChanges Changes() => new(_clock, _ =>
        _locked ? throw new AnbernicException(ErrorKind.NeedsUnlock, "locked") : Task.CompletedTask);

    private PlannedChange Plan(PendingChanges changes, Func<Task>? verify = null, Func<Task>? apply = null) =>
        changes.Add("Install Crash", ["one file"],
            async _ =>
            {
                _calls.Add("verify");
                if (verify is not null) await verify();
            },
            async (_, _) =>
            {
                _calls.Add("apply");
                if (apply is not null) await apply();
                return "done";
            });

    private static Task<string> Apply(PendingChanges changes, PlannedChange change, string? summary = null) =>
        changes.ApplyAsync(change.Id, summary ?? change.Summary, null, Ct);

    private static async Task<ErrorKind> Fails(Func<Task> call) =>
        (await Assert.ThrowsAsync<AnbernicException>(call)).Kind;

    [Fact]
    public async Task Applies_once()
    {
        var changes = Changes();
        var change = Plan(changes);

        Assert.Equal("done", await Apply(changes, change));
        Assert.Equal(ErrorKind.Refused, await Fails(() => Apply(changes, change)));

        Assert.Equal(["verify", "apply"], _calls);
    }

    [Fact]
    public async Task Summary_must_match_exactly()
    {
        var changes = Changes();
        var change = Plan(changes);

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
        var change = Plan(changes);

        _clock.Now += TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1);

        Assert.Equal(ErrorKind.Refused, await Fails(() => Apply(changes, change)));
        Assert.Empty(_calls);
    }

    [Fact]
    public async Task Failed_verify_does_not_use_the_change_up()
    {
        var changes = Changes();
        var fail = true;
        var change = Plan(changes, verify: () => fail
            ? throw new AnbernicException(ErrorKind.Refused, "a game is running")
            : Task.CompletedTask);

        Assert.Equal(ErrorKind.Refused, await Fails(() => Apply(changes, change)));
        fail = false;

        Assert.Equal("done", await Apply(changes, change));
    }

    [Fact]
    public async Task Failed_apply_does_use_it_up()
    {
        var changes = Changes();
        var change = Plan(changes, apply: () => throw new AnbernicException(ErrorKind.Unreachable, "gone"));

        Assert.Equal(ErrorKind.Unreachable, await Fails(() => Apply(changes, change)));
        Assert.Equal(ErrorKind.Refused, await Fails(() => Apply(changes, change)));

        Assert.Equal(["verify", "apply"], _calls);
    }

    [Fact]
    public async Task Locked_session_blocks_before_verify()
    {
        var changes = Changes();
        var change = Plan(changes);
        _locked = true;

        Assert.Equal(ErrorKind.NeedsUnlock, await Fails(() => Apply(changes, change)));
        Assert.Empty(_calls);

        _locked = false;
        Assert.Equal("done", await Apply(changes, change));
    }

    [Fact]
    public async Task Only_one_change_is_applied_at_a_time()
    {
        var changes = Changes();
        var release = new TaskCompletionSource();
        var slow = Plan(changes, apply: () => release.Task);
        var other = Plan(changes);

        var running = Apply(changes, slow);

        Assert.Equal(ErrorKind.Busy, await Fails(() => Apply(changes, other)));
        release.SetResult();
        await running;
        Assert.Equal("done", await Apply(changes, other));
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
