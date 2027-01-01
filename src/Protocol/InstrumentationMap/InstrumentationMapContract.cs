using System.IO;

namespace RealtimeDebugger.Protocol.InstrumentationMap;

/// <summary>Checks the shape of the contents of the Instrumentation Map (nulls, table indexes, the form of hashes). The only validation, shared by readers and writers.</summary>
/// <remarks>
/// <c>required</c> checks only whether the key exists in the JSON; <c>null</c> values and numbers that point outside a table pass. So that no reader silently skips or truncates on its own,
/// they are rejected at the entry point for reading (<see cref="ProjectInstrumentationMapSerializer"/>). The debuggee does not register the project of a rejected Map,
/// and the debugger marks the run as having an "unregistered build". Checking for paths that point outside the storage location belongs to Observation, which uses the paths.
/// </remarks>
public static class InstrumentationMapContract
{
    /// <summary>Throws <see cref="InvalidDataException"/> if the shape is broken.</summary>
    public static void Validate(ProjectInstrumentationMap map)
    {
        if (map == null)
        {
            throw new System.ArgumentNullException(nameof(map));
        }

        if (!ProjectStableKeyContract.IsValidMapValue(map.ProjectStableKey))
        {
            throw Invalid($"an invalid ProjectStableKey. ProjectStableKey={map.ProjectStableKey ?? "(null)"}");
        }

        RequireNotNull(map.ProjectName, "ProjectName");
        RequireNotNull(map.ProjectAbsolutePath, "ProjectAbsolutePath");
        RequireNotNull(map.FileMappings, "FileMappings");
        RequireNotNull(map.StatementMappings, "StatementMappings");
        RequireNotNull(map.StaticTypes, "StaticTypes");

        RequireNotNull(map.LoopMappings, "LoopMappings");
        RequireNotNull(map.LoopUnanalyzedEntryStatementIds, "LoopUnanalyzedEntryStatementIds");

        for (var i = 0; i < map.StaticTypes.Count; i++)
        {
            RequireNotNull(map.StaticTypes[i], $"StaticTypes[{i}]");
        }

        for (var loopId = 0; loopId < map.LoopMappings.Count; loopId++)
        {
            var loop = RequireNotNull(map.LoopMappings[loopId], $"LoopMappings[{loopId}]");
            if ((uint)loop.HeadStatementId >= (uint)map.StatementMappings.Count)
            {
                throw Invalid($"a loop whose HeadStatementId is out of range. LoopId={loopId}, HeadStatementId={loop.HeadStatementId}");
            }

            // A parent precedes its children (at run time, the slots of the inner loops are reset together on the assumption of this order).
            if (loop.ParentLoopId < -1 || loop.ParentLoopId >= loopId)
            {
                throw Invalid($"a loop whose ParentLoopId does not precede it. LoopId={loopId}, ParentLoopId={loop.ParentLoopId}");
            }
        }

        foreach (var entryStatementId in map.LoopUnanalyzedEntryStatementIds)
        {
            if ((uint)entryStatementId >= (uint)map.StatementMappings.Count)
            {
                throw Invalid($"a LoopUnanalyzedEntryStatementIds entry that is out of range. StatementId={entryStatementId}");
            }
        }

        for (var fileId = 0; fileId < map.FileMappings.Count; fileId++)
        {
            var file = RequireNotNull(map.FileMappings[fileId], $"FileMappings[{fileId}]");
            RequireNotNull(file.FileRelativePath, $"FileMappings[{fileId}].FileRelativePath");

            // Readers treat empty as "no build-time hash" (cannot be compared). A non-empty value of the wrong form would make the comparison wrong.
            var hash = RequireNotNull(file.ContentSha256, $"FileMappings[{fileId}].ContentSha256");
            if (hash.Length > 0 && !IsSha256Hex(hash))
            {
                throw Invalid($"a ContentSha256 that is not a lowercase hex SHA-256. FileId={fileId}");
            }

            var methods = RequireNotNull(file.MethodMappings, $"FileMappings[{fileId}].MethodMappings");
            for (var methodId = 0; methodId < methods.Count; methodId++)
            {
                var method = RequireNotNull(methods[methodId], $"FileMappings[{fileId}].MethodMappings[{methodId}]");
                RequireNotNull(method.MethodName, $"FileMappings[{fileId}].MethodMappings[{methodId}].MethodName");
            }
        }

        for (var statementId = 0; statementId < map.StatementMappings.Count; statementId++)
        {
            var statement = RequireNotNull(map.StatementMappings[statementId], $"StatementMappings[{statementId}]");
            var span = RequireNotNull(statement.Span, $"StatementMappings[{statementId}].Span");
            if (span.StartLine < 1 || span.EndLine < span.StartLine)
            {
                // A span without lines cannot be drawn on screen, and readers would end up silently discarding it.
                throw Invalid($"a statement whose span has no lines. StatementId={statementId}, StartLine={span.StartLine}, EndLine={span.EndLine}");
            }
            if ((uint)statement.FileId >= (uint)map.FileMappings.Count)
            {
                throw Invalid($"a statement whose FileId is out of range. StatementId={statementId}, FileId={statement.FileId}");
            }

            // -1 is a statement that belongs to no method (top-level statements, initializers).
            if (statement.MethodId < -1 || statement.MethodId >= map.FileMappings[statement.FileId].MethodMappings.Count)
            {
                throw Invalid($"a statement whose MethodId is out of range. StatementId={statementId}, MethodId={statement.MethodId}");
            }

            // -1 is a statement in code that does not become a node.
            if (statement.ExecutionNodeEntryStatementId < -1 || statement.ExecutionNodeEntryStatementId >= map.StatementMappings.Count)
            {
                throw Invalid($"a statement whose ExecutionNodeEntryStatementId is out of range. StatementId={statementId}, ExecutionNodeEntryStatementId={statement.ExecutionNodeEntryStatementId}");
            }

            // -1 is a statement outside any loop.
            if (statement.LoopId < -1 || statement.LoopId >= map.LoopMappings.Count)
            {
                throw Invalid($"a statement whose LoopId is out of range. StatementId={statementId}, LoopId={statement.LoopId}");
            }

            var locals = RequireNotNull(statement.Locals, $"StatementMappings[{statementId}].Locals");
            for (var i = 0; i < locals.Count; i++)
            {
                var local = RequireNotNull(locals[i], $"StatementMappings[{statementId}].Locals[{i}]");
                RequireNotNull(local.Name, $"StatementMappings[{statementId}].Locals[{i}].Name");
                if (local.StaticTypeId is { } staticTypeId && (uint)staticTypeId >= (uint)map.StaticTypes.Count)
                {
                    throw Invalid($"a local whose StaticTypeId is out of range. StatementId={statementId}, StaticTypeId={staticTypeId}");
                }
            }
        }
    }

    private static T RequireNotNull<T>(T? value, string field)
        where T : class
        => value ?? throw Invalid($"null for {field}");

    private static bool IsSha256Hex(string hash)
    {
        if (hash.Length != 64)
        {
            return false;
        }

        foreach (var c in hash)
        {
            if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            {
                return false;
            }
        }

        return true;
    }

    private static InvalidDataException Invalid(string what)
        => new InvalidDataException($"Instrumentation Map contains {what}.");
}
