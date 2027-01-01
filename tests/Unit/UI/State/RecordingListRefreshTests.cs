using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>Rereading the list of Recordings: if they overlap, the one requested later wins; a failure is not thrown but made a state (lamp), which disappears at the next successful read.</summary>
public sealed class RecordingListRefreshTests
{
    private static readonly RecordingList Older = new([Summary("older")], []);
    private static readonly RecordingList Newer = new([Summary("older"), Summary("newer")], []);

    /// <summary>Even if the reread requested first finishes later, it does not overwrite the result of the reread requested later (the newer list).</summary>
    [Fact]
    public async Task OverlappingRefreshes_ShouldKeepTheLatestRequest()
    {
        var ct = TestContext.Current.CancellationToken;
        var refresh = new RecordingListRefresh(NullLogger.Instance);
        var slow = new TaskCompletionSource<RecordingList>(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = refresh.RefreshAsync(_ => slow.Task, ct);
        Assert.True(await refresh.RefreshAsync(_ => Task.FromResult(Newer), ct));
        slow.SetResult(Older);

        Assert.False(await first);
        Assert.Same(Newer, refresh.Current);
    }

    /// <summary>A failure is not thrown but becomes "may be old", and the list stays as is. It disappears at the next successful read. Only cancellation is thrown.</summary>
    [Fact]
    public async Task Failure_ShouldBecomeAStateUntilTheNextSuccess()
    {
        var ct = TestContext.Current.CancellationToken;
        var refresh = new RecordingListRefresh(NullLogger.Instance);
        await refresh.RefreshAsync(_ => Task.FromResult(Older), ct);

        Assert.True(await refresh.RefreshAsync(_ => Task.FromException<RecordingList>(new IOException("disk")), ct));

        Assert.True(refresh.Failed);
        Assert.Same(Older, refresh.Current);

        await refresh.RefreshAsync(_ => Task.FromResult(Newer), ct);

        Assert.False(refresh.Failed);
        Assert.Same(Newer, refresh.Current);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh.RefreshAsync(_ => Task.FromCanceled<RecordingList>(new CancellationToken(canceled: true)), ct));
    }

    private static RecordingSummary Summary(string id) => new(id, DateTimeOffset.UnixEpoch, null, []);
}
