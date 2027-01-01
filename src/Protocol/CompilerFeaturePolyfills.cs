// The BCL of netstandard2.0 (for Unity and .NET Framework) lacks the compiler types that `required` / `init` need. The compiler resolves them by full name, so defining them here makes them usable.
// System.Text.Json also matches RequiredMemberAttribute by full name, so required takes effect with the attribute here (measured on .NET 10).
// Even if an old implementation does not recognize it, it only degrades to "not validated" and does not break (protocol.md「契約型の可変性」).

namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }

    [AttributeUsage(
        AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Field | AttributeTargets.Property,
        AllowMultiple = false,
        Inherited = false)]
    internal sealed class RequiredMemberAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.All, AllowMultiple = true, Inherited = false)]
    internal sealed class CompilerFeatureRequiredAttribute : Attribute
    {
        public CompilerFeatureRequiredAttribute(string featureName) => FeatureName = featureName;

        public string FeatureName { get; }
    }
}

namespace System.Diagnostics.CodeAnalysis
{
    [AttributeUsage(AttributeTargets.Constructor, AllowMultiple = false, Inherited = false)]
    internal sealed class SetsRequiredMembersAttribute : Attribute
    {
    }
}
