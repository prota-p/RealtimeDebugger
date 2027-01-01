using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using System.Reflection;
using System.Reflection.Emit;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace;

/// <summary>Resolves the static type names of the Map (CLR type names with assembly names) to running Types.</summary>
public sealed class ClrTypeNameResolverTests
{
    [Fact]
    public void Resolve_ShouldResolveAssemblyQualifiedName()
    {
        var resolver = new ClrTypeNameResolver();

        Assert.Equal(typeof(LinkedList<int>), resolver.Resolve(typeof(LinkedList<int>).AssemblyQualifiedName!));
    }

    /// <summary>
    /// A static type name points at the reference at compile time (the facade): <c>System.Single, netstandard</c> in Unity, <c>System.Int32, System.Runtime</c> in .NET.
    /// IL2CPP resolves type forwarding at conversion time and has no facade assemblies, so the type is searched for in the loaded assemblies.
    /// </summary>
    [Theory]
    [InlineData("System.Single, netstandard", typeof(float))]
    [InlineData("System.Single, mscorlib", typeof(float))]
    [InlineData("System.Int32, System.Runtime", typeof(int))]
    [InlineData("System.Collections.Generic.LinkedList`1[[System.Int32, netstandard]], netstandard", typeof(LinkedList<int>))]
    public void Resolve_ShouldFindTheTypeInLoadedAssemblies_WhenTheReferencedAssemblyIsMissing(string clrTypeName, Type expected)
    {
        var resolver = WithoutFacades();

        Assert.Equal(expected, resolver.Resolve(clrTypeName));
    }

    /// <summary>The search is by name only, so when there are two types with the same name, it does not resolve, so as not to mix them up.</summary>
    [Fact]
    public void Resolve_ShouldNotGuess_WhenTheSameTypeNameIsInTwoLoadedAssemblies()
    {
        var duplicate = DefineAssemblyWithType("System.Single");
        var resolver = new ClrTypeNameResolver(
            () => [typeof(object).Assembly, duplicate],
            static _ => (Assembly?)null);

        Assert.Null(resolver.Resolve("System.Single, netstandard"));
    }

    [Fact]
    public void Resolve_ShouldReturnNull_WhenNoLoadedAssemblyHasTheType()
    {
        var resolver = WithoutFacades();

        Assert.Null(resolver.Resolve("Rtd.NoSuchType, netstandard"));
    }

    // ==== C# qualified names (the type of a cast) ====

    /// <summary>A C# name does not distinguish namespaces from nesting, so the lookup goes through the candidate splits. Generics are looked up by the number of type arguments at each segment.</summary>
    [Theory]
    [InlineData(new[] { "System", "Collections", "Generic", "List" }, new[] { 0, 0, 0, 1 }, typeof(List<>))]
    [InlineData(new[] { "System", "Collections", "Generic", "Dictionary", "Enumerator" }, new[] { 0, 0, 0, 2, 0 }, typeof(Dictionary<,>.Enumerator))]
    [InlineData(new[] { "System", "Environment", "SpecialFolder" }, new[] { 0, 0, 0 }, typeof(Environment.SpecialFolder))]
    public void ResolveQualified_ShouldTryEveryNamespaceAndNestingSplit(string[] names, int[] arities, Type expected)
    {
        var resolver = new ClrTypeNameResolver();

        Assert.Equal(expected, resolver.ResolveQualified(names, arities, out var ambiguous));
        Assert.False(ambiguous);
    }

    [Fact]
    public void ResolveQualified_ShouldCountForwardedTypesOnce()
    {
        // In .NET, System.Runtime (a facade) also returns System.Int32 by forwarding. The same Type is not treated as ambiguous.
        var resolver = new ClrTypeNameResolver(
            () => [typeof(object).Assembly, Assembly.Load("System.Runtime")],
            static _ => (Assembly?)null);

        Assert.Equal(typeof(int), resolver.ResolveQualified(["System", "Int32"], [0, 0], out var ambiguous));
        Assert.False(ambiguous);
    }

    [Fact]
    public void ResolveQualified_ShouldReportAmbiguity_WhenTwoAssembliesDefineTheName()
    {
        var first = DefineAssemblyWithType("Game.Laser");
        var second = DefineAssemblyWithType("Game.Laser");
        var resolver = new ClrTypeNameResolver(() => [first, second], static _ => (Assembly?)null);

        Assert.Null(resolver.ResolveQualified(["Game", "Laser"], [0, 0], out var ambiguous));
        Assert.True(ambiguous);
    }

    [Fact]
    public void ResolveQualified_ShouldReturnNull_WhenNothingMatches()
    {
        var resolver = new ClrTypeNameResolver();

        Assert.Null(resolver.ResolveQualified(["Laser"], [0], out var ambiguous));
        Assert.False(ambiguous);
    }

    [Fact]
    public void ResolveQualified_ShouldFindTypesFromAssembliesLoadedAfterAMiss()
    {
        // If a not-found result were remembered, types of assemblies loaded later could not be looked up until the process ends.
        var loaded = new List<Assembly> { typeof(object).Assembly };
        var resolver = new ClrTypeNameResolver(() => [.. loaded], static _ => (Assembly?)null);

        Assert.Null(resolver.ResolveQualified(["Game", "Laser"], [0, 0], out _));
        var late = DefineAssemblyWithType("Game.Laser");
        loaded.Add(late);

        Assert.Equal(late.GetType("Game.Laser"), resolver.ResolveQualified(["Game", "Laser"], [0, 0], out _));
    }

    // Imitates an IL2CPP Player: only the implementation assemblies are loaded, and the facades cannot be loaded
    private static ClrTypeNameResolver WithoutFacades() =>
        new(
            static () => [typeof(object).Assembly, typeof(LinkedList<>).Assembly],
            static _ => (Assembly?)null);

    private static Assembly DefineAssemblyWithType(string fullName)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("RtdDuplicate" + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.Run);
        assembly.DefineDynamicModule("main").DefineType(fullName, TypeAttributes.Public).CreateType();
        return assembly;
    }
}
