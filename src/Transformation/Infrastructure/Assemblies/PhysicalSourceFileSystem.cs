using RealtimeDebugger.Transformation.Domain.Services;

namespace RealtimeDebugger.Transformation.Infrastructure.Assemblies;

internal sealed class PhysicalSourceFileSystem : ISourceFileSystem
{
    public bool Exists(string absolutePath) => File.Exists(absolutePath);

    public byte[] ReadAllBytes(string absolutePath) => File.ReadAllBytes(absolutePath);
}
