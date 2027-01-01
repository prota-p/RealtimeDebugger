using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Transformation.Domain.Models.Planning;
using RealtimeDebugger.Transformation.Domain.Services;

namespace RealtimeDebugger.Transformation.Application.Conversion;

internal static class InstrumentationMapConverter
{
    /// <param name="buildId">Identifier of this build. It is generated at one place, in the caller (one instrumentation = the output of one build).</param>
    public static ProjectInstrumentationMap ToMap(
        InstrumentationPlan plan,
        Guid buildId,
        string projectDirectory,
        string projectName,
        string projectStableKey,
        ISourceFileSystem sourceFiles) => new()
        {
            BuildId = buildId,
            ProjectName = projectName,
            ProjectStableKey = projectStableKey,
            ProjectAbsolutePath = projectDirectory,
            FileMappings = [.. plan.Documents.Select(document => new FileMapping
            {
                FileRelativePath = Path.GetRelativePath(projectDirectory, document.AbsolutePath),
                // The PDB checksum is the SHA256 of the raw bytes the compiler read (same target as SourceContentHash). If absent, read and compute it
                ContentSha256 = document.Sha256 is { } sha256
                    ? Convert.ToHexStringLower(sha256)
                    : SourceContentHash.Compute(sourceFiles.ReadAllBytes(document.AbsolutePath)),
                MethodMappings = [.. document.Methods.Select(method => new MethodMapping { MethodName = method.MethodName, StatementId = method.EntryStatementId })],
            })],
            StatementMappings = [.. plan.Statements.Select(statement => new StatementMapping
            {
                FileId = statement.DocumentIndex,
                MethodId = statement.MethodIndex,
                Span = statement.Span,
                ExecutionNodeEntryStatementId = statement.ExecutionNodeEntryStatementId,
                LoopId = statement.LoopId,
                Locals = [.. statement.Locals.Select(variable => new LocalMapping { Name = variable.Name, StaticTypeId = plan.StaticTypes.IdOf(variable) })],
            })],
            StaticTypes = [.. plan.StaticTypes.Names],
            LoopMappings = [.. plan.Loops.Select(loop => new LoopMapping { HeadStatementId = loop.HeadStatementId, ParentLoopId = loop.ParentLoopId })],
            LoopUnanalyzedEntryStatementIds = [.. plan.LoopUnanalyzedEntryStatementIds],
        };
}
