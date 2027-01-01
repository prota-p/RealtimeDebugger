using System;
using System.Reflection;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

/// <summary>One member shown in observation. Name is the name shown to the user (expressions also use this name).</summary>
[DomainRole(DomainRole.ValueObject)]
internal sealed class InspectableMember
{
    public InspectableMember(string name, MemberInfo member, Type memberType, bool isPublic)
    {
        Name = name;
        Member = member;
        MemberType = memberType;
        IsPublic = isPublic;
    }

    public string Name { get; }

    /// <summary>The underlying <see cref="FieldInfo"/> or <see cref="PropertyInfo"/>.</summary>
    public MemberInfo Member { get; }

    /// <summary>Declared type of the member.</summary>
    public Type MemberType { get; }

    /// <summary>Whether it is public (for a property, the visibility of the getter). An expansion lists public and non-public members separately.</summary>
    public bool IsPublic { get; }

    /// <summary>A reader is created only for members read several times (for a one-time Inspect, creating it takes longer).</summary>
    internal const int ReadsBeforeCompiling = 16;

    // On platforms that cannot compile to machine code (IL2CPP, WebAssembly), expression trees are interpreted and are no faster. The API does not exist in netstandard2.0, so it is read by name
    private static readonly bool CanCompileReaders =
        Type.GetType("System.Runtime.CompilerServices.RuntimeFeature")?.GetProperty("IsDynamicCodeCompiled")?.GetValue(null) as bool? ?? true;

    private Func<object, object?>? _reader;
    private int _reads;

    /// <summary>Reads the value (for copying values). A member read repeatedly is read with a cached reader created from an expression tree.</summary>
    /// <remarks>An exception from a getter is wrapped in <see cref="TargetInvocationException"/> with reflection, and comes out as is with the reader.</remarks>
    public object? ReadValue(object target)
    {
        var reader = _reader;
        if (reader != null)
        {
            return reader(target);
        }

        // The count need not be exact (even if threads race, the creation is merely duplicated)
        if (CanCompileReaders && ++_reads >= ReadsBeforeCompiling)
        {
            _reader = reader = CompileReader() ?? ReadByReflection;
            return reader(target);
        }

        return ReadByReflection(target);
    }

    private object? ReadByReflection(object target) =>
        Member is PropertyInfo property ? property.GetValue(target) : ((FieldInfo)Member).GetValue(target);

    private Func<object, object?>? CompileReader()
    {
        try
        {
            var declaringType = Member.DeclaringType;
            if (declaringType == null)
            {
                return null;
            }

            var target = System.Linq.Expressions.Expression.Parameter(typeof(object), "target");
            var instance = System.Linq.Expressions.Expression.Convert(target, declaringType);
            var access = Member is PropertyInfo property
                ? System.Linq.Expressions.Expression.Property(instance, property)
                : System.Linq.Expressions.Expression.Field(instance, (FieldInfo)Member);
            var boxed = System.Linq.Expressions.Expression.Convert(access, typeof(object));
            return System.Linq.Expressions.Expression.Lambda<Func<object, object?>>(boxed, target).Compile();
        }
#pragma warning disable RTD1801 // No fact is discarded: even if the reader cannot be created, the value can be read the same way by reflection
        catch (Exception)
#pragma warning restore RTD1801
        {
            return null;
        }
    }
}
