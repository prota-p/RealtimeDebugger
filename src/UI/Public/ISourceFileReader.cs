namespace RealtimeDebugger.UI.Public;

/// <summary>
/// Entry for reading source files. The host injects the implementation (the RCL itself does not know the file system).
/// </summary>
public interface ISourceFileReader
{
    /// <summary>Reads by lines. Even when it cannot be read, returns the reason (absent, unreadable) instead of throwing.</summary>
    SourceFileRead Read(string absolutePath);
}

/// <summary>Result of reading a source file.</summary>
public enum SourceFileReadStatus
{
    /// <summary>Read (including an empty file with 0 lines).</summary>
    Read,

    /// <summary>There is no file at the path.</summary>
    NotFound,

    /// <summary>The file exists but cannot be read (IO failure, permissions).</summary>
    Unreadable,
}

/// <summary>Result of reading a source file and its lines. The lines are meaningful only when <see cref="SourceFileReadStatus.Read"/>.</summary>
public readonly record struct SourceFileRead(SourceFileReadStatus Status, IReadOnlyList<string> Lines)
{
    public static SourceFileRead Of(IReadOnlyList<string> lines) => new(SourceFileReadStatus.Read, lines);

    public static SourceFileRead NotFound { get; } = new(SourceFileReadStatus.NotFound, []);

    public static SourceFileRead Unreadable { get; } = new(SourceFileReadStatus.Unreadable, []);
}
