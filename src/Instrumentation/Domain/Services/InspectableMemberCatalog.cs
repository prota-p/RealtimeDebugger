using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Name resolution rules that decide "the instance members shown in observation" per type. Both expansion (children of Inspect / Watch Expression) and expression binding look up here.</summary>
/// <remarks>
/// Rules (aligned with Locals in VS):
/// <list type="bullet">
/// <item>Instance fields, and properties without parameters that have a getter. Public or non-public. static is not included</item>
/// <item>Walk the type from the most derived to the base; for the same name, take only the first found (the derived side), as in C# name hiding. The hidden base side is not shown: expressions cannot reach it</item>
/// <item>Names that cannot be written as C# identifiers (compiler-generated ones such as <c>&lt;X&gt;k__BackingField</c>, <c>IFoo.Bar</c> of explicit interface implementations) are not shown.
/// However, the capture field <c>&lt;x&gt;P</c> of a primary constructor is shown under the user's name <c>x</c></item>
/// <item>The backing field of a field-like event is not shown (it has the same name as the event itself, and its value is a delegate)</item>
/// <item>Members with ref returns and pointer types are not shown (they cannot be boxed as values or evaluated in expressions)</item>
/// </list>
/// A name in an expansion can be written in an expression as is, and is bound to the same member.
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class InspectableMemberCatalog
{
    private const BindingFlags DeclaredInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private static readonly ConcurrentDictionary<Type, Entry> Cache = new ConcurrentDictionary<Type, Entry>();

    /// <summary>List of the members to show. Public first, each group in name order (makes the output deterministic).</summary>
    public static IReadOnlyList<InspectableMember> MembersOf(Type type) => Cache.GetOrAdd(type, Build).Ordered;

    /// <summary>Looks up a member by name (case-sensitive). null for a name that is not shown.</summary>
    public static InspectableMember? Find(Type type, string name) =>
        Cache.GetOrAdd(type, Build).ByName.TryGetValue(name, out var member) ? member : null;

    /// <summary>Order of types in which members are searched. For classes and structs, from itself to the base; for interfaces, itself and the inherited interfaces (reflection does not return inherited ones).</summary>
    public static IEnumerable<Type> SearchOrder(Type type)
    {
        if (type.IsInterface)
        {
            yield return type;
            foreach (var inherited in type.GetInterfaces())
            {
                yield return inherited;
            }

            yield break;
        }

        for (var current = type; current != null; current = current.BaseType)
        {
            yield return current;
        }
    }

    private static Entry Build(Type type)
    {
        var byName = new Dictionary<string, InspectableMember>(StringComparer.Ordinal);

        foreach (var declaring in SearchOrder(type))
        {
            var eventNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var declaredEvent in declaring.GetEvents(DeclaredInstance))
            {
                eventNames.Add(declaredEvent.Name);
            }

            foreach (var property in declaring.GetProperties(DeclaredInstance))
            {
                var getter = property.GetGetMethod(nonPublic: true);
                if (getter == null || property.GetIndexParameters().Length > 0 || IsUnobservable(property.PropertyType) || !IsIdentifier(property.Name))
                {
                    continue;
                }

                Add(byName, new InspectableMember(property.Name, property, property.PropertyType, getter.IsPublic));
            }

            foreach (var field in declaring.GetFields(DeclaredInstance))
            {
                var name = UserNameOf(field.Name);
                if (name == null || eventNames.Contains(field.Name) || IsUnobservable(field.FieldType))
                {
                    continue;
                }

                Add(byName, new InspectableMember(name, field, field.FieldType, field.IsPublic));
            }
        }

        var ordered = new List<InspectableMember>(byName.Values);
        ordered.Sort((a, b) => a.IsPublic != b.IsPublic
            ? (a.IsPublic ? -1 : 1)
            : string.CompareOrdinal(a.Name, b.Name));
        return new Entry(ordered, byName);
    }

    // The walk starts from the derived side, so the name added first wins (C# cannot create a property and a field with the same name in one type).
    private static void Add(Dictionary<string, InspectableMember> byName, InspectableMember member)
    {
        if (!byName.ContainsKey(member.Name))
        {
            byName.Add(member.Name, member);
        }
    }

    // ref returns and pointers (such as ElementMethodTable of Array) cannot be boxed into object as values, and expressions cannot evaluate them either.
    private static bool IsUnobservable(Type type) => type.IsByRef || type.IsPointer;

    /// <summary>Converts a field name to the name shown to the user. A primary constructor capture (<c>&lt;x&gt;P</c>) is <c>x</c>; a name that cannot be written is null.</summary>
    private static string? UserNameOf(string fieldName)
    {
        // CompilerGeneratedNames.PrimaryConstructorParameter in Transformation has the same generated-name convention (they cannot reference each other, so change them as a pair).
        if (fieldName.Length > 3 && fieldName[0] == '<' && fieldName.EndsWith(">P", StringComparison.Ordinal))
        {
            var name = fieldName.Substring(1, fieldName.Length - 3);
            return IsIdentifier(name) ? name : null;
        }

        return IsIdentifier(fieldName) ? fieldName : null;
    }

    private static bool IsIdentifier(string name)
    {
        if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_'))
        {
            return false;
        }

        for (var i = 1; i < name.Length; i++)
        {
            if (!(char.IsLetterOrDigit(name[i]) || name[i] == '_'))
            {
                return false;
            }
        }

        return true;
    }

    private sealed class Entry
    {
        public Entry(IReadOnlyList<InspectableMember> ordered, Dictionary<string, InspectableMember> byName)
        {
            Ordered = ordered;
            ByName = byName;
        }

        public IReadOnlyList<InspectableMember> Ordered { get; }

        public Dictionary<string, InspectableMember> ByName { get; }
    }
}
