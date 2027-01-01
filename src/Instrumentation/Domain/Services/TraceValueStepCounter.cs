using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using System;
using System.Collections;
using System.Collections.Generic;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Wraps a sequence in a "counting wrapper". The steps walked through the wrapper are counted toward the step limit of the evaluation (<see cref="TraceValueStepBudget"/>).</summary>
/// <remarks>
/// If the source is <c>IList&lt;T&gt;</c> or <c>ICollection&lt;T&gt;</c>, <c>System.Linq.Enumerable</c> takes by count and index without enumerating (<c>Count()</c>, <c>ElementAt</c>, <c>Last</c>).
/// Naive wrapping would remove that path and make <c>list.ElementAt(50000)</c> 50,000 steps, so the wrapper also implements the same interfaces and passes the count and index through.
/// What is taken by count and index is not counted. The wrapper only reads, and does not accept operations that modify the source.
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class TraceValueStepCounter
{
    /// <summary>Wraps source in a counting wrapper. null is returned as is (the called side throws the same exception as C#).</summary>
    public static IEnumerable<T> Wrap<T>(IEnumerable<T> source, TraceValueStepBudget budget)
    {
        switch (source)
        {
            case null:
                return null!;
            case CountedEnumerable<T> _:
                return source;
            case IList<T> list:
                return new CountedList<T>(list, budget);
            case ICollection<T> collection:
                return new CountedCollection<T>(collection, budget);
            default:
                return new CountedEnumerable<T>(source, budget);
        }
    }

    /// <summary>
    /// Replacement for <c>Enumerable.TakeLast</c>. For a sequence that can be read by index, reads only the last count elements by index (<c>TakeLast</c> on old platforms enumerates from the start: Unity).
    /// Other sequences are enumerated, keeping the last count elements. In both cases, what was enumerated or read is counted.
    /// </summary>
    /// <param name="isCounted">The steps of enumerating source are already counted (the result of an <c>Enumerable</c> call whose source was wrapped).</param>
    public static IEnumerable<T> TakeLast<T>(IEnumerable<T> source, int count, bool isCounted, TraceValueStepBudget budget)
    {
        if (source == null)
        {
            throw new ArgumentNullException(nameof(source));
        }

        return TakeLastIterator(source, count, isCounted, budget);
    }

    private static IEnumerable<T> TakeLastIterator<T>(IEnumerable<T> source, int count, bool isCounted, TraceValueStepBudget budget)
    {
        if (count <= 0)
        {
            yield break;
        }

        if (source is IList<T> list)
        {
            for (var i = Math.Max(0, list.Count - count); i < list.Count; i++)
            {
                budget.Step();
                yield return list[i];
            }

            yield break;
        }

        var last = new Queue<T>();
        foreach (var item in isCounted ? source : Wrap(source, budget))
        {
            if (last.Count == count)
            {
                last.Dequeue();
            }

            last.Enqueue(item);
        }

        foreach (var item in last)
        {
            yield return item;
        }
    }

    /// <summary>Wraps a sequence that has no element type (the source of <c>Cast</c> or <c>OfType</c>).</summary>
    public static IEnumerable WrapUntyped(IEnumerable source, TraceValueStepBudget budget)
    {
        if (source == null)
        {
            return null!;
        }

        return source is CountedUntyped ? source : new CountedUntyped(source, budget);
    }

    private sealed class CountedUntyped : IEnumerable
    {
        private readonly IEnumerable _source;
        private readonly TraceValueStepBudget _budget;

        public CountedUntyped(IEnumerable source, TraceValueStepBudget budget)
        {
            _source = source;
            _budget = budget;
        }

        public IEnumerator GetEnumerator() => new CountingEnumerator<object?>(Typed(_source.GetEnumerator()), _budget);

        private static IEnumerator<object?> Typed(IEnumerator enumerator) => new UntypedEnumerator(enumerator);
    }

    private sealed class UntypedEnumerator : IEnumerator<object?>
    {
        private readonly IEnumerator _inner;

        public UntypedEnumerator(IEnumerator inner)
        {
            _inner = inner;
        }

        public object? Current => _inner.Current;

        public bool MoveNext() => _inner.MoveNext();

        public void Reset() => _inner.Reset();

        public void Dispose() => (_inner as IDisposable)?.Dispose();
    }

    private class CountedEnumerable<T> : IEnumerable<T>
    {
        private readonly IEnumerable<T> _source;

        public CountedEnumerable(IEnumerable<T> source, TraceValueStepBudget budget)
        {
            _source = source;
            Budget = budget;
        }

        protected TraceValueStepBudget Budget { get; }

        public IEnumerator<T> GetEnumerator() => new CountingEnumerator<T>(_source.GetEnumerator(), Budget);

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private class CountedCollection<T> : CountedEnumerable<T>, ICollection<T>
    {
        private readonly ICollection<T> _collection;

        public CountedCollection(ICollection<T> collection, TraceValueStepBudget budget)
            : base(collection, budget)
        {
            _collection = collection;
        }

        public int Count => _collection.Count;

        public bool IsReadOnly => true;

        public bool Contains(T item) => _collection.Contains(item);

        public void CopyTo(T[] array, int arrayIndex)
        {
            // Copying in bulk (ToArray, ToList) is counted the same as enumerating that number of elements.
            Budget.Add(_collection.Count);
            _collection.CopyTo(array, arrayIndex);
        }

        public void Add(T item) => throw ReadOnly();

        public void Clear() => throw ReadOnly();

        public bool Remove(T item) => throw ReadOnly();

        protected static NotSupportedException ReadOnly() => new NotSupportedException("The sequence is read-only while an expression walks it.");
    }

    private sealed class CountedList<T> : CountedCollection<T>, IList<T>
    {
        private readonly IList<T> _list;

        public CountedList(IList<T> list, TraceValueStepBudget budget)
            : base(list, budget)
        {
            _list = list;
        }

        public T this[int index]
        {
            get => _list[index];
            set => throw ReadOnly();
        }

        public int IndexOf(T item) => _list.IndexOf(item);

        public void Insert(int index, T item) => throw ReadOnly();

        public void RemoveAt(int index) => throw ReadOnly();
    }

    private sealed class CountingEnumerator<T> : IEnumerator<T>
    {
        private readonly IEnumerator<T> _inner;
        private readonly TraceValueStepBudget _budget;

        public CountingEnumerator(IEnumerator<T> inner, TraceValueStepBudget budget)
        {
            _inner = inner;
            _budget = budget;
        }

        public T Current => _inner.Current;

        object? IEnumerator.Current => _inner.Current;

        public bool MoveNext()
        {
            if (!_inner.MoveNext())
            {
                return false;
            }

            _budget.Step();
            return true;
        }

        public void Reset() => _inner.Reset();

        public void Dispose() => _inner.Dispose();
    }
}
