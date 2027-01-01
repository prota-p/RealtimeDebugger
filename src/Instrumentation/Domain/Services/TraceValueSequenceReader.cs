using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Copies the elements of a sequence from the start, up to a fixed number. Done in one pass, and remembers nothing afterwards.</summary>
/// <remarks>
/// A sequence that can be read by index is read by index; others are enumerated. When enumerating, it advances just one more step after the number to copy, to see "whether there is more"
/// (a sequence that has a count is not advanced, because the count tells). The last elements, the total count, and selecting by condition are not provided here (the role of the expression).
/// An element that can be pointed to by index or key gets a name ([2], ["k"]) that, appended to the parent expression, points to that element. For an element that cannot be written so, only the position is returned (the caller builds the name).
/// Enumeration calls user code (MoveNext, index getters). The caller calls this under Observation Suppression.
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class TraceValueSequenceReader
{
    private static readonly ConcurrentDictionary<Type, PairReader?> PairReaders = new ConcurrentDictionary<Type, PairReader?>();

    internal readonly struct Element
    {
        private Element(string name, object? value, int position)
        {
            Name = name;
            Value = value;
            Position = position;
        }

        /// <summary>Name by index or key ([2], ["k"], [0, 1]). Empty for an element pointed to by position.</summary>
        public string Name { get; }

        public object? Value { get; }

        /// <summary>Position counted from the start (from 0). -1 for an element that can be pointed to by index or key.</summary>
        public int Position { get; }

        /// <summary>Whether the element cannot be pointed to by index or key and is pointed to by position.</summary>
        public bool IsByPosition => Position >= 0;

        public static Element Named(string name, object? value) => new Element(name, value, -1);

        public static Element At(int position, object? value) => new Element(string.Empty, value, position);
    }

    /// <summary>Copies the elements of target from the start, up to limit. shape must be the shape of the actual type of target, with <see cref="SequenceShape.IsSequence"/>.</summary>
    public static TraceValueSequence Read(object target, SequenceShape shape, int limit, List<Element> elements)
    {
        long? count = shape.TryReadCount(target, out var known) ? known : (long?)null;

        try
        {
            if (shape.IsIndexable && count != null && !shape.IsDictionary)
            {
                return ReadByIndex(target, shape, limit, (int)count.Value, elements);
            }

            return ReadByEnumeration(target, shape, limit, count, elements);
        }
        catch (Exception ex)
        {
            // Keep what was obtained. Never retry (enumerating again would consume a consuming sequence once more)
            var cause = ex is TargetInvocationException invocation && invocation.InnerException != null ? invocation.InnerException : ex;
            var what = cause is TraceValueStepLimitException stepLimit
                ? "step limit " + stepLimit.Limit.ToString(CultureInfo.InvariantCulture) + " reached"
                : cause.GetType().Name;
            var detail = what + " after " + elements.Count.ToString(CultureInfo.InvariantCulture) + " elements";
            return new TraceValueSequence(TraceValueSequenceStatus.Threw, count, more: false, detail);
        }
    }

    private static TraceValueSequence ReadByIndex(object target, SequenceShape shape, int limit, int count, List<Element> elements)
    {
        var take = Math.Min(limit, count);
        for (var i = 0; i < take; i++)
        {
            elements.Add(Element.Named(IndexName(i), shape.ReadAt(target, i)));
        }

        return new TraceValueSequence(TraceValueSequenceStatus.Taken, count, more: count > take);
    }

    private static TraceValueSequence ReadByEnumeration(object target, SequenceShape shape, int limit, long? count, List<Element> elements)
    {
        var array = shape.ArrayRank > 1 ? (Array)target : null;
        var enumerator = ((IEnumerable)target).GetEnumerator();
        try
        {
            var position = 0;
            while (position < limit && enumerator.MoveNext())
            {
                elements.Add(ToElement(shape, array, position, enumerator.Current));
                position++;
            }

            bool more;
            if (position < limit)
            {
                // Reached the end before limit
                more = false;
                count ??= position;
            }
            else if (count != null)
            {
                more = count.Value > position;
            }
            else
            {
                // For a sequence without a count, advance just one more step to check. If it is the end, the number counted is the total count
                more = enumerator.MoveNext();
                if (!more)
                {
                    count = position;
                }
            }

            return new TraceValueSequence(TraceValueSequenceStatus.Taken, count, more);
        }
        finally
        {
            (enumerator as IDisposable)?.Dispose();
        }
    }

    private static Element ToElement(SequenceShape shape, Array? array, int position, object? item)
    {
        if (array != null)
        {
            return TryMultiIndexName(array, position, out var name) ? Element.Named(name, item) : Element.At(position, item);
        }

        if (shape.IsDictionary && item != null && TryReadPair(item, out var key, out var value) && TryFormatKeyLiteral(key, out var literal))
        {
            // For a dictionary element whose key can be written in an expression, the name is the key and the value is Value (the expression is dict["k"])
            return Element.Named("[" + literal + "]", value);
        }

        return Element.At(position, item);
    }

    private static string IndexName(int index) => "[" + index.ToString(CultureInfo.InvariantCulture) + "]";

    /// <summary>Index tuple ([0, 1]) of the position-th element of a multidimensional array in row-major order. false if any dimension has a lower bound other than 0, because it does not match the indexes of the expression.</summary>
    private static bool TryMultiIndexName(Array array, int position, out string name)
    {
        var rank = array.Rank;
        var indexes = new int[rank];
        var rest = position;
        for (var dimension = rank - 1; dimension >= 0; dimension--)
        {
            if (array.GetLowerBound(dimension) != 0)
            {
                name = string.Empty;
                return false;
            }

            var length = array.GetLength(dimension);
            indexes[dimension] = rest % length;
            rest /= length;
        }

        name = "[" + string.Join(", ", Array.ConvertAll(indexes, i => i.ToString(CultureInfo.InvariantCulture))) + "]";
        return true;
    }

    private static bool TryReadPair(object item, out object? key, out object? value)
    {
        if (item is DictionaryEntry entry)
        {
            key = entry.Key;
            value = entry.Value;
            return true;
        }

        var reader = PairReaders.GetOrAdd(item.GetType(), PairReader.TryCreate);
        if (reader == null)
        {
            key = null;
            value = null;
            return false;
        }

        key = reader.Key.ReadValue(item);
        value = reader.Value.ReadValue(item);
        return true;
    }

    /// <summary>Writes a key as an expression literal. Only forms that the expression grammar accepts and that bind to the key type as is (negative numbers and characters that need escaping are not written).</summary>
    internal static bool TryFormatKeyLiteral(object? key, out string literal)
    {
        switch (key)
        {
            case string text when IsPlain(text):
                literal = "\"" + text + "\"";
                return true;
            case char character when IsPlain(character) && character != '\'':
                literal = "'" + character + "'";
                return true;
            case bool flag:
                literal = flag ? "true" : "false";
                return true;
            case int number when number >= 0:
                literal = number.ToString(CultureInfo.InvariantCulture);
                return true;
            case uint number:
                literal = number.ToString(CultureInfo.InvariantCulture) + "u";
                return true;
            case long number when number >= 0:
                literal = number.ToString(CultureInfo.InvariantCulture) + "L";
                return true;
            case ulong number:
                literal = number.ToString(CultureInfo.InvariantCulture) + "ul";
                return true;
            default:
                literal = string.Empty;
                return false;
        }
    }

    private static bool IsPlain(string text)
    {
        foreach (var character in text)
        {
            if (!IsPlain(character) || character == '"')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPlain(char character) => character != '\\' && !char.IsControl(character);

    /// <summary>Reader of Key and Value of KeyValuePair&lt;K, V&gt;.</summary>
    private sealed class PairReader
    {
        private PairReader(PropertyInfo key, PropertyInfo value)
        {
            Key = new InspectableMember(key.Name, key, key.PropertyType, isPublic: true);
            Value = new InspectableMember(value.Name, value, value.PropertyType, isPublic: true);
        }

        public InspectableMember Key { get; }

        public InspectableMember Value { get; }

        public static PairReader? TryCreate(Type type)
        {
            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(KeyValuePair<,>))
            {
                return null;
            }

            return new PairReader(type.GetProperty("Key")!, type.GetProperty("Value")!);
        }
    }
}
