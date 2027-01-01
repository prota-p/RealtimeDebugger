using RealtimeDebugger.Observation.Domain.Models.Processes;

namespace RealtimeDebugger.Tests.RealEnvironment.Unity;

/// <summary>Looks up the statement to observe in the Instrumentation Map of the Unity game assembly.</summary>
internal static class GameMap
{
    /// <summary>The first statement that captures <paramref name="variableName"/> among the methods whose name contains <paramref name="methodNamePart"/>.</summary>
    public static int FindStatementCapturing(ObservedProject project, string methodNamePart, string variableName)
    {
        var map = project.InstrumentationMap!;
        var methods = map.FileMappings
            .SelectMany((file, fileId) => file.MethodMappings.Select((method, methodId) => (fileId, methodId, method.MethodName)))
            .Where(method => method.MethodName.Contains(methodNamePart, StringComparison.Ordinal))
            .Select(method => (method.fileId, method.methodId))
            .ToHashSet();

        return map.StatementMappings
            .Select((statement, statementId) => (statement, statementId))
            .First(entry => methods.Contains((entry.statement.FileId, entry.statement.MethodId))
                && entry.statement.Locals.Any(variable => variable.Name == variableName))
            .statementId;
    }
}
