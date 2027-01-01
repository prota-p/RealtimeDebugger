namespace RealtimeDebugger.Tests.Architecture.Governance.Core;

/// <summary>Helper that derives the namespace to check (policy data) from a reflection type.</summary>
public static class TypeNamespaces
{
    public static string GetNamespacePrefix(Type type, int segmentsToTrim = 0)
    {
        var currentNamespace = type.Namespace
            ?? throw new ArgumentException("A type without a namespace cannot be used in ArchitectureTests", nameof(type));

        for (var i = 0; i < segmentsToTrim; i++)
        {
            var lastDotIndex = currentNamespace.LastIndexOf('.');
            if (lastDotIndex < 0)
            {
                throw new ArgumentException(
                    $"Cannot trim {segmentsToTrim} segments from the namespace '{type.Namespace}'",
                    nameof(segmentsToTrim));
            }

            currentNamespace = currentNamespace[..lastDotIndex];
        }

        return currentNamespace;
    }
}
