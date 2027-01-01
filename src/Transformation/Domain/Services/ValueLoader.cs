using Mono.Cecil;
using Mono.Cecil.Cil;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Transformation.Domain.Models.Planning;

namespace RealtimeDebugger.Transformation.Domain.Services;

/// <summary>Makes the IL that follows a <see cref="VariableRoute"/> and loads the value of a variable as object (loading of probe values).</summary>
/// <remarks>
/// Fields of generic display classes and state machines become field references instantiated with the type arguments of the root type, and the type of the value read is also substituted before boxing.
/// If an instance on the way (a class display class, <c>&lt;&gt;4__this</c>) is null, null is loaded without throwing an exception
/// (a probe must not change the execution of the user's statement. A display class is null before creation).
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class ValueLoader
{
    /// <param name="end">Instruction directly after the value has been loaded (where the null path joins).</param>
    /// <returns>Static type of the variable (the type before boxing, with byref and type modifiers removed).</returns>
    public static TypeReference Emit(List<Instruction> probe, ILProcessor il, MethodDefinition method, VariableRoute route, Instruction end)
    {
        TypeReference current;
        switch (route.Root)
        {
            case VariableRouteRoot.This:
                probe.Add(il.Create(OpCodes.Ldarg_0));
                var self = SelfInstance(method.DeclaringType);
                current = method.DeclaringType.IsValueType ? new ByReferenceType(self) : self;
                break;
            case VariableRouteRoot.Argument:
                var parameter = method.Parameters[route.RootIndex];
                probe.Add(il.Create(OpCodes.Ldarg, parameter));
                current = parameter.ParameterType;
                break;
            default:
                var local = method.Body.Variables[route.RootIndex];
                probe.Add(il.Create(OpCodes.Ldloc, local));
                current = local.VariableType;
                break;
        }

        Instruction? nullPath = null;
        foreach (var token in route.FieldTokens)
        {
            var field = (FieldDefinition)method.Module.LookupToken(token);
            var holder = current;
            if (holder is ByReferenceType byReference)
            {
                holder = byReference.ElementType;
                if (!holder.IsValueType)
                {
                    probe.Add(il.Create(OpCodes.Ldind_Ref));
                }
            }

            if (!holder.IsValueType)
            {
                nullPath ??= il.Create(OpCodes.Pop);
                probe.Add(il.Create(OpCodes.Dup));
                probe.Add(il.Create(OpCodes.Brfalse, nullPath));
            }

            var instance = holder as GenericInstanceType ?? (field.DeclaringType.HasGenericParameters ? SelfInstance(field.DeclaringType) as GenericInstanceType : null);
            probe.Add(il.Create(OpCodes.Ldfld, instance is null ? field : new FieldReference(field.Name, field.FieldType, instance)));
            current = Substitute(field.FieldType, instance);
        }

        if (current is ByReferenceType reference)
        {
            current = reference.ElementType;
            probe.Add(il.Create(OpCodes.Ldobj, current));
        }

        if (current.IsValueType || current.IsGenericParameter)
        {
            probe.Add(il.Create(OpCodes.Box, current));
        }

        if (nullPath is not null)
        {
            probe.Add(il.Create(OpCodes.Br, end));
            probe.Add(nullPath);
            probe.Add(il.Create(OpCodes.Ldnull));
        }

        // volatile fields and the like have a type with modifiers. Modifiers do not affect type identity
        while (current is IModifierType modified)
        {
            current = modified.ElementType;
        }

        return current;
    }

    /// <summary>Type definition instantiated with its own type parameters (as is if not generic).</summary>
    private static TypeReference SelfInstance(TypeDefinition type)
    {
        if (!type.HasGenericParameters)
        {
            return type;
        }

        var instance = new GenericInstanceType(type);
        foreach (var parameter in type.GenericParameters)
        {
            instance.GenericArguments.Add(parameter);
        }

        return instance;
    }

    /// <summary>Replaces the type parameters (`!n`) of the field's declaring type with the type arguments of the instantiated instance.</summary>
    private static TypeReference Substitute(TypeReference type, GenericInstanceType? instance)
    {
        if (instance is null)
        {
            return type;
        }

        switch (type)
        {
            case GenericParameter { Type: GenericParameterType.Type } parameter when parameter.Position < instance.GenericArguments.Count:
                return instance.GenericArguments[parameter.Position];
            case GenericInstanceType generic:
            {
                var substituted = new GenericInstanceType(generic.ElementType);
                foreach (var argument in generic.GenericArguments)
                {
                    substituted.GenericArguments.Add(Substitute(argument, instance));
                }

                return substituted;
            }
            case ArrayType array:
                return new ArrayType(Substitute(array.ElementType, instance), array.Rank);
            case ByReferenceType byReference:
                return new ByReferenceType(Substitute(byReference.ElementType, instance));
            default:
                return type;
        }
    }
}
