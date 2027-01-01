using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.UI.State.Focus;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>
/// How the names of the place of the Focus (ProjectStableKey and relative path) are held: the names either "do not exist" or "match the identity", and changing the run or the read source does not rewrite the place.
/// </summary>
public sealed class FocusStatePlaceNameTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherRun = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Rebuilt = Guid.Parse("44444444-4444-4444-4444-444444444444");

    /// <summary>Changes only the run: the place (file, method, statement) and its names stay, and the numbers valid only within a run (node, tick) come off.</summary>
    [Fact]
    public void SwitchRun_ShouldKeepThePlaceAndItsNames_AndDropTheNodeAndTheTick()
    {
        var focus = NamedFocus();
        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 1, methodIndex: 2, statementId: null, nodeId: 5);
        focus.SeekTo(140);
        var changes = CountChanges(focus);

        focus.SwitchRun(OtherRun);

        Assert.Equal((OtherRun, BuildId, 1, 2), (focus.RunId!.Value, focus.BuildId!.Value, focus.FileIndex!.Value, focus.MethodIndex!.Value));
        Assert.Equal(("src/App", "B.cs"), (focus.ProjectStableKey, focus.FileRelativePath));
        Assert.Null(focus.ExecutionNodeId);
        Assert.False(focus.IsPinned);
        Assert.Equal(1, changes());

        focus.SwitchRun(OtherRun);
        Assert.Equal(1, changes());
    }

    /// <summary>Selecting another identity (build or file) clears the names (old names are never held together with a new identity). They stay when selecting again within the same file.</summary>
    [Fact]
    public void Select_ShouldDropTheNames_OnlyWhenTheBuildOrTheFileMoves()
    {
        var focus = NamedFocus();

        focus.SelectMethod(RunId, BuildId, fileIndex: 1, methodIndex: 0);
        focus.SelectStatement(9);
        focus.JumpToStatement(RunId, BuildId, fileIndex: 1, statementId: 4, tickSeq: 140);
        focus.SelectHit(RunId, BuildId, fileIndex: 1, statementId: 4, tickSeq: 140, hitSeq: 1);
        Assert.Equal(("src/App", "B.cs"), (focus.ProjectStableKey, focus.FileRelativePath));

        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        Assert.Equal(((string?)null, (string?)null), (focus.ProjectStableKey, focus.FileRelativePath));

        focus.NamePlace("src/App", "A.cs");
        focus.SelectRun(RunId, Rebuilt, fileIndex: 0);
        Assert.Equal(((string?)null, (string?)null), (focus.ProjectStableKey, focus.FileRelativePath));
    }

    [Fact]
    public void EnterRecordingAndReturnToLive_ShouldKeepTheNames_WhenThePlaceIsHandedBackAsIs()
    {
        var focus = NamedFocus();

        focus.EnterRecording("rec-1", RunId, BuildId, fileIndex: 1, null, null, tickSeq: null);
        Assert.Equal(("src/App", "B.cs"), (focus.ProjectStableKey, focus.FileRelativePath));

        focus.ReturnToLive(OtherRun, BuildId, fileIndex: 1, null, null);
        Assert.Equal(("src/App", "B.cs"), (focus.ProjectStableKey, focus.FileRelativePath));

        focus.ReturnToLive(OtherRun, null, null, null, null);
        Assert.Null(focus.ProjectStableKey);
    }

    /// <summary>
    /// When moved to another build, the method, statement, and node come off (never silently attached to the indexes of another build). If the identity is the same, only the names are placed and the selection stays.
    /// </summary>
    [Fact]
    public void BindPlace_ShouldDropTheInnerFocus_OnlyWhenTheBuildOrTheFileChanges()
    {
        var focus = NamedFocus();
        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 1, methodIndex: 2, statementId: null, nodeId: 5);
        var changes = CountChanges(focus);

        focus.BindPlace(BuildId, fileIndex: 1, "src/App", "B.cs");
        Assert.Equal((2, 5L, 0), (focus.MethodIndex!.Value, focus.ExecutionNodeId!.Value, changes()));

        focus.BindPlace(Rebuilt, fileIndex: 0, "src/App", "B.cs");
        Assert.Equal((Rebuilt, 0), (focus.BuildId!.Value, focus.FileIndex!.Value));
        Assert.Equal(("src/App", "B.cs"), (focus.ProjectStableKey, focus.FileRelativePath));
        Assert.Null(focus.MethodIndex);
        Assert.Null(focus.ExecutionNodeId);
        Assert.Equal(1, changes());
    }

    // A Focus with file 1 (B.cs) selected and its names placed.
    private static FocusState NamedFocus()
    {
        var focus = new FocusState(NullLogger<FocusState>.Instance);
        focus.SelectFile(RunId, BuildId, fileIndex: 1);
        focus.NamePlace("src/App", "B.cs");
        return focus;
    }

    private static Func<int> CountChanges(FocusState focus)
    {
        var count = 0;
        focus.Changed += () => count++;
        return () => count;
    }
}
