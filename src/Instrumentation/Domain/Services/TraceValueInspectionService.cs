using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Copies an evaluated value as specified by the Trace Value Extent and makes it a tree of TraceValueNode.</summary>
/// <remarks>
/// Member selection, conversion of read exceptions to error nodes, and limits on levels and counts are the operation on the observed target itself, so they are domain rules.
/// If the value of the expression (the root) is a sequence and its elements are copied, the root has only elements as children (no members mixed in), and levels are counted from each element.
/// Otherwise, levels are counted from the root. Even if a member at an intermediate level is a sequence, it is not enumerated (only a sequence mark and the count are added).
/// The number of nodes has a limit, filled from levels near the root (breadth first). The excess is cut and marked.
/// Inspect, and hits of Watch Expressions with an explicit extent, go through here. Member lists are kept per type, and values are read with <see cref="InspectableMember.ReadValue"/>.
/// Expansion lists by the actual type and expressions bind by the static type, so inconsistent children get the mark "the child expression needs a cast of the parent" and the cast type name.
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal sealed class TraceValueInspectionService(IClrTypeNameResolver typeNames)
{
    private readonly CastTypeNameFormatter _castTypeNames = new CastTypeNameFormatter(typeNames);
    private readonly ConcurrentDictionary<(Type Static, Type Runtime), CastPlan?> _castPlans = new ConcurrentDictionary<(Type Static, Type Runtime), CastPlan?>();

    /// <summary>Makes a node from an evaluation result with the extent used when nothing is written for an Inspect.</summary>
    public TraceValueNode BuildEvaluationNode(string expression, TraceValueEvaluation evaluation, Type staticType)
        => BuildEvaluationNode(expression, evaluation, staticType, TraceValueExtent.InspectDefault, out _);

    /// <summary>Makes a node from an evaluation result as specified by extent. staticType is the static type of the result of the expression. used is the extent actually used (with the number of elements filled in).</summary>
    public TraceValueNode BuildEvaluationNode(
        string expression,
        TraceValueEvaluation evaluation,
        Type staticType,
        TraceValueExtent extent,
        out TraceValueExtent used)
    {
        var root = new Draft(TraceValueNode.FromEvaluation(expression, evaluation, extent.Chars), evaluation.Value, staticType);
        used = extent.WithElements(0);

        if (root.Node.Kind != TraceValueKind.Object || evaluation.Value == null)
        {
            return root.Node;
        }

        var shape = SequenceShape.Of(evaluation.Value.GetType());
        var elements = !shape.IsSequence
            ? 0
            : extent.Elements ?? (shape.HasCount ? TraceValueExtent.InspectDefaultElements : 0);
        used = extent.WithElements(elements);

        // The root is not counted. Nodes created as children are counted
        var budget = new Budget(TraceValueExtent.MaxNodes - 1);
        var pending = new Queue<(Draft Draft, int Depth)>();

        if (elements > 0)
        {
            TakeElements(root, shape, elements, extent.Depth, budget, pending);
        }
        else
        {
            if (shape.IsSequence)
            {
                root.Sequence = NotTaken(shape, evaluation.Value);
            }

            pending.Enqueue((root, extent.Depth));
        }

        while (pending.Count > 0)
        {
            var (draft, depth) = pending.Dequeue();
            if (depth > 0 && draft.Node.Kind == TraceValueKind.Object && draft.Value != null)
            {
                ExpandMembers(draft, depth, budget, pending);
            }
        }

        return root.Freeze();
    }

    private void TakeElements(Draft root, SequenceShape shape, int elements, int depth, Budget budget, Queue<(Draft Draft, int Depth)> pending)
    {
        var target = root.Value!;
        var limit = Math.Min(elements, budget.Remaining);
        var taken = new List<TraceValueSequenceReader.Element>(Math.Min(limit, 16));
        var sequence = TraceValueSequenceReader.Read(target, shape, limit, taken);
        budget.Take(taken.Count);

        if (limit < elements && sequence.Status == TraceValueSequenceStatus.Taken && sequence.More)
        {
            // Stopped by the limit on the number of nodes, not by the element count
            root.Limited = true;
        }

        // When an element expression (parent expression + name) cannot be bound with the static type of the parent, have it built by casting the parent
        var runtimeType = target.GetType();
        var indexNeedsCast = runtimeType != root.StaticType && !CanIndex(root.StaticType, shape);
        PositionAccess? byPosition = null;

        // There is one type to cast the parent to per sequence. Set only when some element needs the cast
        Type? castType = null;
        var children = new Draft[taken.Count];
        for (var i = 0; i < taken.Count; i++)
        {
            var element = taken[i];
            TraceValueNode node;
            Type staticType;
            bool needsCast;
            if (element.IsByPosition)
            {
                byPosition ??= PositionAccess.Of(root.StaticType, runtimeType, shape);
                node = Describe(byPosition.NameOf(element.Position), element.Value);
                staticType = byPosition.ElementType;
                needsCast = byPosition.CastType != null;
                castType ??= byPosition.CastType;
            }
            else
            {
                node = Describe(element.Name, element.Value);
                staticType = shape.IsDictionary ? shape.DictionaryValueType : shape.ElementType;
                needsCast = indexNeedsCast;
                castType = indexNeedsCast ? runtimeType : castType;
            }

            children[i] = new Draft(needsCast ? node.AsNeedingCast() : node, element.Value, staticType);
            pending.Enqueue((children[i], depth));
        }

        if (castType != null)
        {
            root.CastTypeName = _castTypeNames.Format(castType);
        }

        root.Children = children;
        root.Sequence = sequence;
    }

    /// <summary>Whether the element expression (index) can be bound with the static type of the parent as is.</summary>
    private static bool CanIndex(Type staticType, SequenceShape runtimeShape)
    {
        var staticShape = SequenceShape.Of(staticType);
        if (runtimeShape.ArrayRank > 0)
        {
            return staticShape.ArrayRank == runtimeShape.ArrayRank;
        }

        return runtimeShape.IsDictionary ? staticShape.IsDictionary : staticShape.IsIndexable;
    }

    /// <summary>How to build an expression that points by position to an element that cannot be pointed to by index or key (<c>parent.ElementAt(2)</c>). Decided once per sequence.</summary>
    /// <remarks>
    /// <c>Enumerable.ElementAt</c> attaches to <c>IEnumerable&lt;T&gt;</c>. If the static type of the parent expression decides a single <c>T</c>, it is attached as is;
    /// if only the actual type decides it, the parent is cast. For a sequence where neither decides it (a type that is only <c>IEnumerable</c>), <c>Cast&lt;object&gt;()</c> is inserted.
    /// </remarks>
    private sealed class PositionAccess
    {
        private readonly string _prefix;

        private PositionAccess(string prefix, Type elementType, Type? castType)
        {
            _prefix = prefix;
            ElementType = elementType;
            CastType = castType;
        }

        /// <summary>Static type of the element (the type of the result of the built expression).</summary>
        public Type ElementType { get; }

        /// <summary>Type to cast the parent expression to. null if it can be built with the static type of the parent as is.</summary>
        public Type? CastType { get; }

        public string NameOf(int position)
            => _prefix + "ElementAt(" + position.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";

        public static PositionAccess Of(Type staticType, Type runtimeType, SequenceShape shape)
        {
            // Dictionaries and arrays are cast to the actual type, so that the same single cast as for indexed elements (["k"], [0, 1]) is enough.
            // Others are cast to IEnumerable<T> (the actual type of an iterator has a compiler-made name that is hard to write in an expression)
            var toRuntime = shape.IsDictionary || shape.ArrayRank > 0;

            var bound = SingleEnumerable(staticType);
            if (bound != null)
            {
                return new PositionAccess(string.Empty, bound.GetGenericArguments()[0], castType: null);
            }

            var actual = SingleEnumerable(runtimeType);
            if (actual != null)
            {
                return new PositionAccess(string.Empty, actual.GetGenericArguments()[0], toRuntime ? runtimeType : actual);
            }

            var isEnumerable = typeof(System.Collections.IEnumerable).IsAssignableFrom(staticType);
            return new PositionAccess(
                "Cast<object>().",
                typeof(object),
                isEnumerable ? null : toRuntime ? runtimeType : typeof(System.Collections.IEnumerable));
        }

        /// <summary>The <c>IEnumerable&lt;T&gt;</c> the type has. Returned only when there is exactly one (with two or more, type inference in the expression cannot decide on one).</summary>
        private static Type? SingleEnumerable(Type type)
        {
            Type? found = null;
            if (type.IsInterface && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                found = type;
            }

            foreach (var candidate in type.GetInterfaces())
            {
                if (candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>) && candidate != found)
                {
                    if (found != null)
                    {
                        return null;
                    }

                    found = candidate;
                }
            }

            return found;
        }
    }

    private void ExpandMembers(Draft draft, int depth, Budget budget, Queue<(Draft Draft, int Depth)> pending)
        => draft.Children = ReadMembers(draft, depth, budget, pending);

    private Draft[]? ReadMembers(Draft draft, int depth, Budget budget, Queue<(Draft Draft, int Depth)> pending)
    {
        var target = draft.Value!;
        try
        {
            // Which members are shown under which names follows the same rules as expression binding (InspectableMemberCatalog).
            var runtimeType = target.GetType();
            var members = InspectableMemberCatalog.MembersOf(runtimeType);
            if (members.Count == 0)
            {
                return null;
            }

            var count = Math.Min(members.Count, budget.Remaining);
            if (count < members.Count)
            {
                draft.Limited = true;
            }

            if (count == 0)
            {
                return null;
            }

            budget.Take(count);
            var plan = runtimeType == draft.StaticType
                ? null
                : _castPlans.GetOrAdd((draft.StaticType, runtimeType), key => BuildCastPlan(key.Static, key.Runtime));

            var children = new Draft[count];
            for (var i = 0; i < count; i++)
            {
                var node = ReadMember(members[i], target, out var value);
                node = members[i].IsPublic ? node : node.AsNonPublic();
                node = plan != null && plan.NeedsCast[i] ? node.AsNeedingCast() : node;
                children[i] = new Draft(node, value, members[i].MemberType);
                pending.Enqueue((children[i], depth - 1));
            }

            draft.CastTypeName = plan?.TypeName ?? string.Empty;
            return children;
        }
        catch (Exception ex)
        {
            // Never drop the whole evaluation result because expansion failed (the value and type of the node were obtained). Empty children would look like "an object without members",
            // so place one child with the reason. A getter exception per member becomes an error node on the expansion side.
            return new[] { new Draft(MembersUnreadableNode(ex), null, typeof(object)) };
        }
    }

    private static TraceValueNode MembersUnreadableNode(Exception ex)
        => new TraceValueNode(
            string.Empty,
            string.Empty,
            $"<members could not be read: {ex.GetType().Name}>",
            TraceValueKind.Unspecified,
            Array.Empty<TraceValueNode>(),
            TraceValueEvaluationStatus.EvaluationThrew);

    /// <summary>For each member of the actual type, checks whether the static type binds to the same member. If all can be bound, no cast is needed (null).</summary>
    private CastPlan? BuildCastPlan(Type staticType, Type runtimeType)
    {
        var members = InspectableMemberCatalog.MembersOf(runtimeType);
        var needsCast = new bool[members.Count];
        var any = false;
        for (var i = 0; i < members.Count; i++)
        {
            var bound = InspectableMemberCatalog.Find(staticType, members[i].Name);
            needsCast[i] = bound == null || !BindsToSameMember(bound.Member, members[i].Member);
            any |= needsCast[i];
        }

        return any ? new CastPlan(_castTypeNames.Format(runtimeType), needsCast) : null;
    }

    // Equality of MemberInfo depends on ReflectedType, so compare by identity in the metadata.
    // An overridden property reaches the same getter by a virtual call even when bound from the static type side, so compare by the base definition of the getter.
    private static bool BindsToSameMember(MemberInfo bound, MemberInfo shown)
    {
        if (bound is PropertyInfo boundProperty && shown is PropertyInfo shownProperty)
        {
            var boundGetter = boundProperty.GetGetMethod(nonPublic: true)?.GetBaseDefinition();
            var shownGetter = shownProperty.GetGetMethod(nonPublic: true)?.GetBaseDefinition();
            return boundGetter != null && shownGetter != null && SameMetadata(boundGetter, shownGetter);
        }

        return SameMetadata(bound, shown);
    }

    private static bool SameMetadata(MemberInfo a, MemberInfo b) => a.MetadataToken == b.MetadataToken && a.Module == b.Module;

    private static TraceValueNode ReadMember(InspectableMember member, object target, out object? value)
    {
        try
        {
            value = member.ReadValue(target);
        }
        catch (Exception ex)
        {
            var cause = ex is TargetInvocationException invocationException && invocationException.InnerException != null
                ? invocationException.InnerException
                : ex;
            var declaredTypeName = member.MemberType.FullName ?? member.MemberType.Name;
            value = null;
            return new TraceValueNode(member.Name, declaredTypeName, $"<get threw {cause.GetType().Name}>", TraceValueKind.Unspecified);
        }

        return Describe(member.Name, value);
    }

    /// <summary>Makes a node from a child value. If it is a sequence, adds the fact that "it is a sequence" and the count (when readable), without enumerating.</summary>
    private static TraceValueNode Describe(string name, object? value)
    {
        var node = TraceValueNode.From(name, value);
        if (value == null || node.Kind != TraceValueKind.Object)
        {
            return node;
        }

        var shape = SequenceShape.Of(value.GetType());
        return shape.IsSequence ? node.WithSequence(NotTaken(shape, value)) : node;
    }

    private static TraceValueSequence NotTaken(SequenceShape shape, object value)
        => new TraceValueSequence(
            TraceValueSequenceStatus.NotTaken,
            shape.TryReadCount(value, out var count) ? count : (long?)null,
            more: false);

    /// <summary>Decision for a pair of (static type, actual type). NeedsCast is in the same order as <see cref="InspectableMemberCatalog.MembersOf"/> of the actual type.</summary>
    private sealed class CastPlan
    {
        public CastPlan(string typeName, bool[] needsCast)
        {
            TypeName = typeName;
            NeedsCast = needsCast;
        }

        public string TypeName { get; }

        public bool[] NeedsCast { get; }
    }

    /// <summary>Remaining number of nodes that can be created from one value.</summary>
    private sealed class Budget
    {
        public Budget(int remaining)
        {
            Remaining = remaining;
        }

        public int Remaining { get; private set; }

        public void Take(int count) => Remaining -= count;
    }

    /// <summary>A node under construction. Children are added breadth first, and at the end it becomes a tree of immutable nodes.</summary>
    private sealed class Draft
    {
        public Draft(TraceValueNode node, object? value, Type staticType)
        {
            Node = node;
            Value = value;
            StaticType = staticType;
        }

        public TraceValueNode Node { get; }

        public object? Value { get; }

        public Type StaticType { get; }

        public Draft[]? Children { get; set; }

        public string CastTypeName { get; set; } = string.Empty;

        public TraceValueSequence? Sequence { get; set; }

        public bool Limited { get; set; }

        public TraceValueNode Freeze()
        {
            var node = Node;
            if (Children != null)
            {
                var children = new TraceValueNode[Children.Length];
                for (var i = 0; i < children.Length; i++)
                {
                    children[i] = Children[i].Freeze();
                }

                node = node.WithChildren(children, CastTypeName);
            }

            if (Sequence != null)
            {
                node = node.WithSequence(Sequence);
            }

            return Limited ? node.AsNodeLimited() : node;
        }
    }
}
