using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Tests.Fixtures.Protocol;

/// <summary>
/// Builds fragments of <see cref="ProjectInstrumentationMap"/> for tests.
/// </summary>
/// <remarks>
/// All properties of the contract types are required (to detect a missing one as corruption), so every test would have to write
/// even the items it does not care about. The defaults are gathered here in one place, to keep **only the values the test depends on** in the test body.
/// Placed in Fixtures because both unit and integration tests use it.
/// </remarks>
internal static class InstrumentationMapFactory
{
    public const string DefaultProjectStableKey = "src/App";

    public static ProjectInstrumentationMap Map(
        Guid? buildId = null,
        string projectStableKey = DefaultProjectStableKey,
        string projectName = "App",
        List<FileMapping>? files = null,
        List<StatementMapping>? statements = null,
        string projectAbsolutePath = @"C:\repo\src\App",
        List<string>? staticTypes = null,
        List<LoopMapping>? loops = null,
        List<int>? loopUnanalyzedEntryStatementIds = null) =>
        new()
        {
            BuildId = buildId ?? Guid.NewGuid(),
            ProjectStableKey = projectStableKey,
            ProjectName = projectName,
            ProjectAbsolutePath = projectAbsolutePath,
            FileMappings = files ?? [],
            StatementMappings = statements ?? [],
            StaticTypes = staticTypes ?? [],
            LoopMappings = loops ?? [],
            LoopUnanalyzedEntryStatementIds = loopUnanalyzedEntryStatementIds ?? [],
        };

    public static LoopMapping Loop(int headStatementId, int parentLoopId = -1) =>
        new() { HeadStatementId = headStatementId, ParentLoopId = parentLoopId };

    public static FileMapping File(
        string fileRelativePath,
        List<MethodMapping>? methods = null,
        string? contentSha256 = null) =>
        new()
        {
            FileRelativePath = fileRelativePath,
            ContentSha256 = contentSha256 ?? Sha256Of(fileRelativePath),
            MethodMappings = methods ?? [],
        };

    public static MethodMapping Method(string methodName, int statementId = 0) =>
        new() { MethodName = methodName, StatementId = statementId };

    public static StatementMapping Statement(
        int fileId = 0,
        int methodId = 0,
        int startLine = 1,
        int? endLine = null,
        int startColumn = 0,
        int endColumn = 0,
        List<LocalMapping>? locals = null,
        int executionNodeEntryStatementId = -1,
        int loopId = -1) =>
        new()
        {
            FileId = fileId,
            MethodId = methodId,
            Locals = locals ?? [],
            Span = Span(startLine, endLine, startColumn, endColumn),
            ExecutionNodeEntryStatementId = executionNodeEntryStatementId,
            LoopId = loopId,
        };

    /// <summary>Columns are 1-based and the end is exclusive (the same as the output of Transformation). 0 is allowed for tests as column unknown = the whole line.</summary>
    public static StatementSpan Span(int startLine = 1, int? endLine = null, int startColumn = 0, int endColumn = 0) =>
        new()
        {
            StartLine = startLine,
            EndLine = endLine ?? startLine,
            StartColumn = startColumn,
            EndColumn = endColumn,
        };

    public static LocalMapping Local(string name, int? staticTypeId = null) =>
        new() { Name = name, StaticTypeId = staticTypeId };

    /// <summary>A deterministic dummy hex, used on the path that requires a content hash (drift detection).</summary>
    public static string Sha256Of(string seed) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed)))
            .ToLowerInvariant();
}
