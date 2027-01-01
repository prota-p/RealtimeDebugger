using RealtimeDebugger.Governance;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

/// <summary>Shape of an actual type viewed as a sequence (whether it has a count, whether it can be read by index, whether it is a dictionary). Examined only once per type and remembered.</summary>
/// <remarks>
/// There are two questions, and they take effect separately. Whether it has a count (arrays, the ICollection family) decides "whether to list it without being asked" and Count = N in the summary;
/// whether it can be read by index (arrays, the IList family) decides "whether expressions can point to its elements". A type that is only IEnumerable is a sequence whose enumeration runs computation.
/// A summary is made on every hit, so the path that reads the count is an allocation-free delegate.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed class SequenceShape
{
    private static readonly ConcurrentDictionary<Type, SequenceShape> Cache = new ConcurrentDictionary<Type, SequenceShape>();
    private static readonly SequenceShape NotSequence = new SequenceShape();
    private static readonly MethodInfo GenericCollectionCount = typeof(SequenceShape).GetMethod(nameof(CountOfCollection), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo GenericReadOnlyCollectionCount = typeof(SequenceShape).GetMethod(nameof(CountOfReadOnlyCollection), BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly Func<object, int>? _count;
    private readonly Func<object, int, object?>? _itemAt;

    private SequenceShape()
    {
        ElementType = typeof(object);
        DictionaryValueType = typeof(object);
    }

    private SequenceShape(Type type)
    {
        IsSequence = true;
        ArrayRank = type.IsArray ? type.GetArrayRank() : 0;
        ElementType = FindElementType(type);
        IsDictionary = FindDictionaryValueType(type, out var valueType);
        DictionaryValueType = valueType;
        HasOwnToString = DeclaresToString(type);
        _count = BuildCountReader(type);
        _itemAt = BuildItemReader(type);
    }

    /// <summary>Whether it is a sequence (has IEnumerable; string is not treated as a sequence).</summary>
    public bool IsSequence { get; }

    /// <summary>Whether it has a count. A type that has one is a finished container, and enumerating it only reads its contents.</summary>
    public bool HasCount => _count != null;

    /// <summary>Whether elements can be read by a single index from 0 (one-dimensional arrays, the IList family).</summary>
    public bool IsIndexable => _itemAt != null;

    /// <summary>Whether it is a dictionary (elements are key-value pairs).</summary>
    public bool IsDictionary { get; }

    /// <summary>Number of dimensions of the array. 0 if not an array.</summary>
    public int ArrayRank { get; }

    /// <summary>Static type of the elements (T of IEnumerable&lt;T&gt;; object if unknown).</summary>
    public Type ElementType { get; }

    /// <summary>Static type of the dictionary values. object if not a dictionary or unknown.</summary>
    public Type DictionaryValueType { get; }

    /// <summary>Whether it defines ToString() itself. ToString() of a type that does not says only the type name.</summary>
    public bool HasOwnToString { get; }

    public static SequenceShape Of(Type type)
    {
        if (type == typeof(string) || !typeof(IEnumerable).IsAssignableFrom(type))
        {
            return NotSequence;
        }

        return Cache.GetOrAdd(type, t => new SequenceShape(t));
    }

    /// <summary>Reads the count. false if it has no count or reading it threw.</summary>
    public bool TryReadCount(object target, out int count)
    {
        count = 0;
        if (_count == null)
        {
            return false;
        }

        try
        {
            count = _count(target);
            return count >= 0;
        }
#pragma warning disable RTD1801 // If Count of a user's container throws, it appears in the summary and expansion as "a sequence of unknown count" (sequence.count is absent from the response)
        catch (Exception)
#pragma warning restore RTD1801
        {
            return false;
        }
    }

    /// <summary>Reads an element by index. Can be called only when <see cref="IsIndexable"/>.</summary>
    public object? ReadAt(object target, int index) => _itemAt!(target, index);

    /// <summary>Summary that says the count. Only sequences that have a count and whose ToString() says only the type name return non-null (int[5] for an array, Count = 5 for others).</summary>
    public string? FormatCountSummary(object target)
    {
        if (!HasCount || HasOwnToString)
        {
            return null;
        }

        if (ArrayRank > 0)
        {
            return FormatArraySummary((Array)target);
        }

        return TryReadCount(target, out var count)
            ? "Count = " + count.ToString(CultureInfo.InvariantCulture)
            : null;
    }

    private static string FormatArraySummary(Array array)
    {
        // Following C# notation, write the size of this array immediately after the type name of the innermost element (int[3][] is "3 of int[]")
        var innermost = array.GetType().GetElementType()!;
        var trailing = new StringBuilder();
        while (innermost.IsArray)
        {
            trailing.Append('[').Append(',', innermost.GetArrayRank() - 1).Append(']');
            innermost = innermost.GetElementType()!;
        }

        var text = new StringBuilder(KeywordOrName(innermost)).Append('[');
        for (var dimension = 0; dimension < array.Rank; dimension++)
        {
            if (dimension > 0)
            {
                text.Append(", ");
            }

            text.Append(array.GetLength(dimension).ToString(CultureInfo.InvariantCulture));
        }

        return text.Append(']').Append(trailing).ToString();
    }

    private static string KeywordOrName(Type type)
    {
        switch (Type.GetTypeCode(type))
        {
            case TypeCode.Boolean: return "bool";
            case TypeCode.Byte: return "byte";
            case TypeCode.SByte: return "sbyte";
            case TypeCode.Char: return "char";
            case TypeCode.Int16: return "short";
            case TypeCode.UInt16: return "ushort";
            case TypeCode.Int32 when !type.IsEnum: return "int";
            case TypeCode.UInt32 when !type.IsEnum: return "uint";
            case TypeCode.Int64 when !type.IsEnum: return "long";
            case TypeCode.UInt64 when !type.IsEnum: return "ulong";
            case TypeCode.Single: return "float";
            case TypeCode.Double: return "double";
            case TypeCode.Decimal: return "decimal";
            case TypeCode.String: return "string";
            default: return type == typeof(object) ? "object" : type.Name;
        }
    }

    private static bool DeclaresToString(Type type)
    {
        if (type.IsArray)
        {
            return false;
        }

        var method = type.GetMethod(nameof(ToString), BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
        return method != null && method.DeclaringType != typeof(object) && method.DeclaringType != typeof(ValueType);
    }

    private static Type FindElementType(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType()!;
        }

        return FindGenericInterface(type, typeof(IEnumerable<>))?.GetGenericArguments()[0] ?? typeof(object);
    }

    private static bool FindDictionaryValueType(Type type, out Type valueType)
    {
        var generic = FindGenericInterface(type, typeof(IDictionary<,>)) ?? FindGenericInterface(type, typeof(IReadOnlyDictionary<,>));
        if (generic != null)
        {
            valueType = generic.GetGenericArguments()[1];
            return true;
        }

        valueType = typeof(object);
        return typeof(IDictionary).IsAssignableFrom(type);
    }

    private static Func<object, int>? BuildCountReader(Type type)
    {
        if (type.IsArray)
        {
            return target => ((Array)target).Length;
        }

        if (typeof(ICollection).IsAssignableFrom(type))
        {
            return target => ((ICollection)target).Count;
        }

        var collection = FindGenericInterface(type, typeof(ICollection<>));
        if (collection != null)
        {
            return BuildGenericCountReader(collection, GenericCollectionCount);
        }

        var readOnly = FindGenericInterface(type, typeof(IReadOnlyCollection<>));
        return readOnly != null ? BuildGenericCountReader(readOnly, GenericReadOnlyCollectionCount) : null;
    }

    private static Func<object, int> BuildGenericCountReader(Type closedInterface, MethodInfo openHelper)
    {
        try
        {
            var helper = openHelper.MakeGenericMethod(closedInterface.GetGenericArguments()[0]);
            return (Func<object, int>)helper.CreateDelegate(typeof(Func<object, int>));
        }
        catch (Exception)
        {
            // An ahead-of-time compiled runtime (IL2CPP) sometimes cannot create, at run time, a combination of type arguments that was not generated.
            // In that case, read by reflection (slow, and allocates)
            var getter = closedInterface.GetProperty(nameof(ICollection.Count))!.GetGetMethod()!;
            return target => (int)getter.Invoke(target, null)!;
        }
    }

    private static int CountOfCollection<T>(object target) => ((ICollection<T>)target).Count;

    private static int CountOfReadOnlyCollection<T>(object target) => ((IReadOnlyCollection<T>)target).Count;

    private static Func<object, int, object?>? BuildItemReader(Type type)
    {
        if (type.IsArray && type.GetArrayRank() != 1)
        {
            return null;
        }

        if (typeof(IList).IsAssignableFrom(type))
        {
            return (target, index) => ((IList)target)[index];
        }

        var list = FindGenericInterface(type, typeof(IList<>)) ?? FindGenericInterface(type, typeof(IReadOnlyList<>));
        if (list == null)
        {
            return null;
        }

        // This path is taken only by Inspect and by Watch Expressions with an explicit extent, so read by reflection
        var getter = list.GetProperty("Item")!.GetGetMethod()!;
        return (target, index) =>
        {
            try
            {
                return getter.Invoke(target, new object[] { index });
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                throw ex.InnerException;
            }
        };
    }

    private static Type? FindGenericInterface(Type type, Type openInterface)
    {
        if (type.IsInterface && type.IsGenericType && type.GetGenericTypeDefinition() == openInterface)
        {
            return type;
        }

        foreach (var candidate in type.GetInterfaces())
        {
            if (candidate.IsGenericType && candidate.GetGenericTypeDefinition() == openInterface)
            {
                return candidate;
            }
        }

        return null;
    }
}
