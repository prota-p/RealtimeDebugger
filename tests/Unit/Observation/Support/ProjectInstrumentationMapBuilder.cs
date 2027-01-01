using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Tests.Unit.Observation.Support;

/// <summary>Fluently builds a <see cref="ProjectInstrumentationMap"/> with file / method / statement mappings.</summary>
/// <remarks>
/// The order of files, methods and statements is a precondition specific to the test, so the caller lists them, which keeps them readable from the test body.
/// FileId / MethodId / StatementId are all indexes in the order of addition (the same rule by which the product resolves them).
/// <see cref="InstrumentationMapFactory"/> owns the default values of the contract types.
/// </remarks>
internal sealed class ProjectInstrumentationMapBuilder
{
    private readonly List<FileMapping> _files = [];
    private readonly List<StatementMapping> _statements = [];

    private Guid _buildId = Guid.NewGuid();
    private string _projectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;

    public ProjectInstrumentationMapBuilder WithBuildId(Guid buildId)
    {
        _buildId = buildId;
        return this;
    }

    public ProjectInstrumentationMapBuilder WithProjectStableKey(string projectStableKey)
    {
        _projectStableKey = projectStableKey;
        return this;
    }

    /// <summary>Adds one file, and declares the method names that belong to it and their representative StatementIds.</summary>
    public ProjectInstrumentationMapBuilder AddFile(string fileRelativePath, params (string MethodName, int StatementId)[] methods)
    {
        _files.Add(InstrumentationMapFactory.File(
            fileRelativePath,
            [.. methods.Select(method => InstrumentationMapFactory.Method(method.MethodName, method.StatementId))]));

        return this;
    }

    /// <summary>Adds one statement (the StatementId is the index in the order of addition).</summary>
    public ProjectInstrumentationMapBuilder AddStatement(int fileId, int methodId, int startLine)
    {
        _statements.Add(InstrumentationMapFactory.Statement(fileId, methodId, startLine));
        return this;
    }

    public ProjectInstrumentationMap Build() =>
        InstrumentationMapFactory.Map(
            buildId: _buildId,
            projectStableKey: _projectStableKey,
            files: _files,
            statements: _statements);
}
