using System.Diagnostics.CodeAnalysis;

namespace RealtimeDebugger.Observation.Application.Files;

/// <summary>Kind of a read result. Keeps the expected failures (missing, unreadable, over the limit) apart, without mixing them into null or false.</summary>
internal enum ReadStatus
{
    Read,
    Missing,
    Unreadable,
    TooLarge,
}

/// <summary>Result returned by the ports that read files and the readers that parse their content. Has a value only when it could be read, and a reason when it could not.</summary>
internal readonly record struct ReadResult<T>
{
    private readonly T? _value;

    private ReadResult(ReadStatus status, T? value, string reason)
    {
        Status = status;
        _value = value;
        Reason = reason;
    }

    public ReadStatus Status { get; }

    /// <summary>Reason why it could not be read (diagnostic data; empty when it was read or is missing).</summary>
    public string Reason { get; }

    public bool IsRead => Status == ReadStatus.Read;

    public static ReadResult<T> Read(T value) => new(ReadStatus.Read, value, string.Empty);

    public static ReadResult<T> Missing { get; } = new(ReadStatus.Missing, default, string.Empty);

    public static ReadResult<T> Unreadable(string reason) => new(ReadStatus.Unreadable, default, reason);

    public static ReadResult<T> TooLarge(string reason) => new(ReadStatus.TooLarge, default, reason);

    public bool TryGetValue([MaybeNullWhen(false)] out T value)
    {
        value = _value!;
        return IsRead;
    }

    /// <summary>Passes on a result that could not be read as a result of another type (must not be used for a result that was read).</summary>
    public ReadResult<TOther> AsFailure<TOther>() => Status switch
    {
        ReadStatus.Missing => ReadResult<TOther>.Missing,
        ReadStatus.TooLarge => ReadResult<TOther>.TooLarge(Reason),
        _ => ReadResult<TOther>.Unreadable(Reason),
    };
}
