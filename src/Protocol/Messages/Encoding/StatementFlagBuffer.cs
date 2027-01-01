using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace RealtimeDebugger.Protocol.Messages.Encoding;

/// <summary>A set of bit flags, one per statement. Shared primitive that encodes / decodes the wire representation (array of 32-bit words) of executed_bits / enabled_bits.</summary>
/// <remarks>
/// Both Instrumentation (internal state for the execution record and the Tracepoint enabled flags) and Observation (building the Tracepoint snapshot,
/// decoding executed_bits) share the same bit layout (statementId = wordIndex * 32 + bit), so
/// knowledge of the layout must not leave this type. It is not a message but a representation rule for bit fields of the wire contract, so
/// it lives in `Messages/Encoding/` (following the Protocol placement rule that a contract and its read/write mechanism live together).
/// </remarks>
public sealed class StatementFlagBuffer
{
    private const int BitsPerInt = 32;
    private const int BitMask = BitsPerInt - 1;

    private readonly int[] _words;

    public StatementFlagBuffer(int statementCount)
    {
        if (statementCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(statementCount), "Statement count must be non-negative.");
        }

        StatementCount = statementCount;
        _words = new int[(statementCount + BitMask) / BitsPerInt];
    }

    public int StatementCount { get; }

    public int WordCount => _words.Length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(int statementId)
    {
        if (!TryGetWordAndMask(statementId, out var wordIndex, out var mask))
        {
            return;
        }

        _words[wordIndex] |= mask;
    }

    /// <summary>Sets the bit (from multiple threads). If statementId is out of range, sets nothing and returns false (the caller counts it as an inconsistency).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AtomicSet(int statementId)
    {
        if (!TryGetWordAndMask(statementId, out var wordIndex, out var mask))
        {
            return false;
        }

        AtomicOr(ref _words[wordIndex], mask);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSet(int statementId)
    {
        if (!TryGetWordAndMask(statementId, out var wordIndex, out var mask))
        {
            return false;
        }

        return (_words[wordIndex] & mask) != 0;
    }

    private void Clear()
    {
        Array.Clear(_words, 0, _words.Length);
    }

    public void ApplySnapshot(IReadOnlyList<int> snapshotWords)
    {
        if (snapshotWords == null)
        {
            throw new ArgumentNullException(nameof(snapshotWords));
        }

        Clear();
        var length = Math.Min(_words.Length, snapshotWords.Count);
        for (var i = 0; i < length; i++)
        {
            _words[i] = snapshotWords[i];
        }
    }

    private void CopyTo(int[] destination)
    {
        if (destination == null)
        {
            throw new ArgumentNullException(nameof(destination));
        }

        var length = Math.Min(_words.Length, destination.Length);
        for (var i = 0; i < length; i++)
        {
            destination[i] = _words[i];
        }

        if (destination.Length > length)
        {
            Array.Clear(destination, length, destination.Length - length);
        }
    }

    public int[] ToArray()
    {
        var snapshot = new int[_words.Length];
        CopyTo(snapshot);
        return snapshot;
    }

    public void CopyAndClearTo(int[] destination)
    {
        if (destination == null)
        {
            throw new ArgumentNullException(nameof(destination));
        }

        var length = Math.Min(_words.Length, destination.Length);
        for (var i = 0; i < length; i++)
        {
            destination[i] = Interlocked.Exchange(ref _words[i], 0);
        }

        if (destination.Length > length)
        {
            Array.Clear(destination, length, destination.Length - length);
        }
    }

    /// <summary>The decode side: enumerates the set statementIds in ascending order from the wire representation (array of 32-bit words). Shares the bit layout with encode (Set / CopyAndClearTo).</summary>
    public static IEnumerable<int> EnumerateSetBits(IReadOnlyList<int> words, int statementCount)
    {
        for (var wordIndex = 0; wordIndex < words.Count; wordIndex++)
        {
            var word = words[wordIndex];
            if (word == 0)
            {
                continue;
            }

            for (var bit = 0; bit < BitsPerInt; bit++)
            {
                if ((word & (1 << bit)) == 0)
                {
                    continue;
                }

                var statementId = (wordIndex * BitsPerInt) + bit;
                if (statementId >= statementCount)
                {
                    yield break;
                }

                yield return statementId;
            }
        }
    }

    /// <summary>Number of words in a wire representation that holds one bit per statement.</summary>
    // Counts in long so that it does not overflow even when the statement count is near the int maximum.
    public static int WordCountOf(int statementCount) => (int)(((long)Math.Max(statementCount, 0) + BitMask) / BitsPerInt);

    /// <summary>Encodes a sequence of statementIds into the wire representation (an array of <see cref="WordCountOf"/> words). Ignores out-of-range statementIds.</summary>
    public static int[] EncodeSetBits(ReadOnlySpan<int> statementIds, int statementCount)
    {
        var words = new int[WordCountOf(statementCount)];
        foreach (var statementId in statementIds)
        {
            if (statementId >= 0 && statementId < statementCount)
            {
                words[statementId / BitsPerInt] |= 1 << (statementId & BitMask);
            }
        }

        return words;
    }

    /// <summary>The highest statementId that is set in the wire representation. -1 if none is set.</summary>
    public static int HighestSetStatementId(IReadOnlyList<int> words)
    {
        if (words == null)
        {
            throw new ArgumentNullException(nameof(words));
        }

        for (var wordIndex = words.Count - 1; wordIndex >= 0; wordIndex--)
        {
            var word = (uint)words[wordIndex];
            if (word == 0)
            {
                continue;
            }

            var bit = BitMask;
            while ((word & (1u << bit)) == 0)
            {
                bit--;
            }

            return (wordIndex * BitsPerInt) + bit;
        }

        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryGetWordAndMask(int statementId, out int wordIndex, out int mask)
    {
        if ((uint)statementId >= (uint)StatementCount)
        {
            wordIndex = 0;
            mask = 0;
            return false;
        }

        wordIndex = statementId / BitsPerInt;
        mask = 1 << (statementId & BitMask);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AtomicOr(ref int location, int value)
    {
        // check-before-set: a bit is idempotent within a tick, so if it is already set, leave with only a read.
        // Keeps the steady state read-only and avoids cross-core cache line contention from atomic RMW.
        int oldValue = Volatile.Read(ref location);
        if ((oldValue & value) == value)
        {
            return;
        }

        int newValue;
        do
        {
            newValue = oldValue | value;
            var observed = Interlocked.CompareExchange(ref location, newValue, oldValue);
            if (observed == oldValue)
            {
                return;
            }

            oldValue = observed;
        } while ((oldValue & value) != value);
    }
}
