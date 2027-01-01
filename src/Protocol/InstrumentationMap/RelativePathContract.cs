using System;

namespace RealtimeDebugger.Protocol.InstrumentationMap;

/// <summary>Lexical contract common to relative paths under a storage location (<c>FileRelativePath</c>, <c>ProjectStableKey</c>, file names inside a recording).</summary>
/// <remarks>
/// <para>
/// Checks that the received string is "a sequence of segments under the storage location" without touching the file system. Rejects forms that can point outside the storage location and
/// forms that Windows reinterprets as another name: empty, <c>.</c>, and <c>..</c> segments; <c>:</c> (drives, alternate data streams); control characters;
/// a trailing <c>.</c> or space in a segment (Win32 drops it, giving another name); reserved names (<c>CON</c>, <c>NUL</c>, etc.; the same even with an extension);
/// a leading separator (rooted, UNC, and device paths).
/// </para>
/// <para>
/// This checks the form only; do not rely on it alone. The side that opens the path separately checks that the assembled path stays under the storage location.
/// </para>
/// </remarks>
public static class RelativePathContract
{
    private static readonly string[] ReservedNames =
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        // Windows also reads superscript 1 to 3 (U+00B9, U+00B2, U+00B3) as device numbers.
        "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>Returns whether the value is valid as a relative path. Accepts both <c>/</c> and <c>\</c> as separators (the writer of the Map uses the separator of the OS it was built on).</summary>
    public static bool IsValid(string? value) => IsValid(value, allowBackslash: true);

    /// <summary>Returns whether the value is valid as a relative path. If <paramref name="allowBackslash"/> is false, the only separator is <c>/</c> (values containing <c>\</c> are rejected).</summary>
    public static bool IsValid(string? value, bool allowBackslash)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var start = 0;
        for (var i = 0; i <= value!.Length; i++)
        {
            if (i < value.Length && value[i] != '/' && value[i] != '\\')
            {
                continue;
            }

            if (i < value.Length && value[i] == '\\' && !allowBackslash)
            {
                return false;
            }

            if (!IsValidSegment(value.AsSpan(start, i - start)))
            {
                return false;
            }

            start = i + 1;
        }

        return true;
    }

    /// <summary>Returns whether the value is valid as one path segment (a folder name or file name). Rejects values that contain a separator.</summary>
    public static bool IsValidSegment(ReadOnlySpan<char> segment)
    {
        if (segment.Length == 0 || segment.SequenceEqual(".".AsSpan()) || segment.SequenceEqual("..".AsSpan()))
        {
            return false;
        }

        var last = segment[segment.Length - 1];
        if (last == '.' || last == ' ')
        {
            return false;
        }

        foreach (var c in segment)
        {
            if (c == ':' || c == '/' || c == '\\' || char.IsControl(c))
            {
                return false;
            }
        }

        return !IsReservedName(segment);
    }

    // Win32 opens a reserved name as a device even when it has an extension or trailing spaces (`NUL.txt`, `COM1 .log`).
    private static bool IsReservedName(ReadOnlySpan<char> segment)
    {
        var dot = segment.IndexOf('.');
        var stem = (dot < 0 ? segment : segment.Slice(0, dot)).TrimEnd(' ');
        foreach (var reserved in ReservedNames)
        {
            if (stem.Equals(reserved.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
