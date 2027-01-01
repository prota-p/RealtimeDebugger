using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Rename;

namespace RealtimeDebugger.Dev.RefactorCli.Commands;

/// <summary>Symbol resolution and rename settings shared by <see cref="RenameCommand"/> and <see cref="RenameBatchCommand"/>.</summary>
internal static class SymbolRenameSupport
{
    /// <summary>Resolves a symbol that has a source definition from a metadata name (or type metadata name.member name).</summary>
    public static async Task<ISymbol?> FindSymbolAsync(Solution solution, string symbolName)
    {
        foreach (var project in solution.Projects)
        {
            var compilation = await project.GetCompilationAsync();
            if (compilation == null)
            {
                continue;
            }

            // First, resolve it as a type
            var type = compilation.GetTypeByMetadataName(symbolName);
            if (type != null && IsInSource(type))
            {
                return type;
            }

            // If it cannot be resolved as a type, resolve it as "type.member"
            var lastDot = symbolName.LastIndexOf('.');
            if (lastDot <= 0)
            {
                continue;
            }

            var containingTypeName = symbolName[..lastDot];
            var memberName = symbolName[(lastDot + 1)..];
            var containingType = compilation.GetTypeByMetadataName(containingTypeName);
            if (containingType == null)
            {
                continue;
            }

            var members = containingType.GetMembers(memberName).Where(IsInSource).ToArray();
            if (members.Length == 0)
            {
                continue;
            }

            if (members.Length > 1)
            {
                // Overloads of the same name are renamed together with RenameOverloads=true, so the first one represents them
                Console.WriteLine($"Note: {members.Length} overloads found. Renaming all (RenameOverloads).");
            }

            return members[0];
        }

        return null;
    }

    /// <summary>Builds the rename settings. `--rename-file` is applied only to type renames.</summary>
    /// <remarks>
    /// Making the file name follow a member name makes no sense (actual example: a member rename tried
    /// to rename `Constants.cs` to `Name.cs`). Decided by the kind of symbol and dropped.
    /// </remarks>
    public static SymbolRenameOptions BuildOptions(ISymbol symbol, bool includeStrings, bool excludeComments, bool renameFile)
        => new(
            RenameOverloads: true,
            RenameInStrings: includeStrings,
            RenameInComments: !excludeComments,
            RenameFile: renameFile && symbol is INamedTypeSymbol);

    public static void PrintSymbolNotFound(string symbolName)
    {
        Console.Error.WriteLine($"Symbol not found in source: {symbolName}");
        Console.Error.WriteLine("(Specify the CLR metadata name: `1 for generics, + for nested types, TypeName.MemberName for members.)");
    }

    private static bool IsInSource(ISymbol symbol) => symbol.Locations.Any(l => l.IsInSource);
}
