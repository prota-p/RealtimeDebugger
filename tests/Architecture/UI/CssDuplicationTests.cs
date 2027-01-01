using RealtimeDebugger.DevCli.Css;
using RealtimeDebugger.Tests.Architecture.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Support.ArchitectureTestHelpers;

namespace RealtimeDebugger.Tests.Architecture.UI;

/// <summary>
/// Same looks in scoped CSS (coding-standards-ui.md「スタイル」). How groups are found is shared with <c>dotnet dev.cs csscheck</c>,
/// and this checks that the groups found match the list of groups (containers) a human judged and allowed.
/// </summary>
public class CssDuplicationTests
{
    private const string ComponentsRoot = "src/UI/Components/";

    /// <summary>
    /// Groups allowed as containers (the content differs each time and only the skeleton is the same). A group is identified by the sequence of its members (file from Components, and selector).
    /// When a member is added it becomes a different group, so it is judged again at that time.
    /// </summary>
    private static readonly JudgedGroup[] Judged =
    [
        new("StatusBar/StatusBarPane.razor.css .status-bar・Toolbar/ToolbarPane.razor.css .toolbar",
            "Container: one-line bars at the top and bottom of the screen. Each Pane draws its own content"),
        new("Code/CodeViewPane.razor.css .code-view・ObservationConfiguration/ObservationSetsPane.razor.css .configuration-list・TraceLog/TraceLogPane.razor.css .trace-log・Values/ValuesPane.razor.css .values-pane",
            "Container: outer frame of a Pane (the skeleton that stacks vertically). The content differs for each Pane"),
        new("ObservationConfiguration/ObservationSetsPane.razor.css .configuration-toolbar・Recordings/RecordingsListView.razor.css .recordings-bar・Shared/NoticeBar.razor.css .notice-bar・TraceLog/TraceLogColumnHeader.razor.css .trace-columns・TraceLog/TraceLogPane.razor.css .trace-log-bar・Values/ValuesPane.razor.css .values-header",
            "Container: one-line bar above a Pane or a list (operation bar, notice bar, column headings). The content (buttons, input fields, toggles, text) differs for each"),
        new("Methods/MethodListPane.razor.css .method-list・Scope/ScopeTreePane.razor.css .scope-tree",
            "Container: outer frame of a Pane with a list of rows (a bar or heading on top, the rest for the virtualized list). The content differs for each Pane"),
        new("Methods/MethodRowView.razor.css .method-row・ObservationConfiguration/ObservationSetsPane.razor.css .configuration-set-choice・ObservationConfiguration/ScreenshotDialog.razor.css .screenshot-dialog-kind, .screenshot-dialog-window-choice・QuickJump/QuickJumpPalette.razor.css .quick-jump-row・Scope/ScopeRowView.razor.css .scope-row・TraceLog/TraceLogRowView.razor.css .trace-row・Values/VariableTreeView.razor.css .var-row",
            "Container: row of a list. The content and indentation differ for each list"),
        new("ObservationConfiguration/AlwaysScreenshotView.razor.css .always-item・ObservationConfiguration/ObservationRowView.razor.css .observation-row・ObservationConfiguration/ObservationSetHeadingView.razor.css .set-heading",
            "Container: list row divided into columns (heading of a set, row of a set, permanent row). The columns and lines differ for each row"),
        new("ObservationConfiguration/AlwaysScreenshotView.razor.css .always-line・ObservationConfiguration/ObservationRowView.razor.css .observation-line",
            "Container: one line of a two-line row. The content (text, note, capture target) differs for each row"),
        new("Shared/ModalFrame.razor.css .modal-card・Shared/Popover.razor.css .popover-card",
            "Container: card of a small window (with and without a backdrop). The position and arrangement differ, and the user of the card draws the content"),
    ];

    [Fact]
    public void SharedLooksAcrossComponents_ShouldBeJudged()
    {
        var repository = DocumentPolicy.Repository;
        var root = Path.GetFullPath(Governance.Core.SourceScan.FindRepositoryRoot());
        // Reads in the same order as csscheck (order of the full path on disk). The grouping can be affected by the reading order
        var sources = repository.Files
            .Where(file => file.StartsWith(ComponentsRoot, StringComparison.Ordinal) && file.EndsWith(".razor.css", StringComparison.Ordinal))
            .OrderBy(file => Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)), StringComparer.Ordinal)
            .Select(file => (File: file[ComponentsRoot.Length..], Text: repository.Tree.Read(file)))
            .ToList();
        Assert.NotEmpty(sources);

        var found = CssDuplicates.Report(sources, CssDuplicates.DefaultMinShared)
            .Select(group => new FoundGroup(Key(group), $"Shared declarations ({group.Shared.Count}): {string.Join("; ", group.Shared.Order(StringComparer.Ordinal))}"))
            .ToList();

        AssertSatisfied(JudgedGroupRule.Scan(found, Judged, ArchitecturePolicies.Ui.SharedLooksAreJudged));
    }

    private static string Key(CssGroup group) =>
        string.Join("・", group.Members.Select(member => $"{member.File} {member.Selector}").Order(StringComparer.Ordinal));
}
