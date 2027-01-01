using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Observation.Infrastructure.ControlApi;

/// <summary>JSON settings for the bodies (requests, responses) of the Control API. The wire shape is determined by these settings and the DTOs of Public.</summary>
internal static class ControlApiJson
{
    /// <summary>Name of the field that expresses the kind of a trace event (<c>hit</c>, <c>waitStart</c>, <c>waitEnd</c>).</summary>
    public const string TraceEventKindProperty = "kind";

    /// <summary>The Web defaults (camelCase, case-insensitive reading) plus a converter that reads and writes enums as camelCase strings, and the field for the kind of a trace event.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        // The kind of a trace event is added here, without writing JSON attributes on the domain types (these settings and the DTOs of Public are what determine the wire shape).
        options.TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { AddTraceEventKind, OmitDefaultValueFields } };
        // Freeze it at creation. Results.Json tries to put its own resolver into options without a resolver, so if the first two responses
        // overlap, one writes after the other has frozen it, resulting in a 500.
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>The expansion and truncation fields of a value node (<see cref="VariableNode"/>) and <c>localsNotRecorded</c> of a hit are not written if they have the default value (if a field is absent, it has the default value).</summary>
    /// <remarks>Hits have many values, and in most nodes these have the default value. The name, type name, summary, kind, children, and evaluation status are always written.</remarks>
    private static void OmitDefaultValueFields(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Type == typeof(TraceHitEntry))
        {
            foreach (var property in typeInfo.Properties)
            {
                if (property.Name == "localsNotRecorded")
                {
                    property.ShouldSerialize = static (_, value) => value is true;
                }
            }

            return;
        }

        if (typeInfo.Type != typeof(VariableNode))
        {
            return;
        }

        foreach (var property in typeInfo.Properties)
        {
            property.ShouldSerialize = property.Name switch
            {
                "isNonPublic" or "needsCast" or "isNodeLimited" => static (_, value) => value is true,
                "childCastTypeName" => static (_, value) => value is string { Length: > 0 },
                "sequence" or "originalLength" => static (_, value) => value is not null,
                _ => property.ShouldSerialize,
            };
        }
    }

    private static void AddTraceEventKind(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Type != typeof(TraceEventEntry))
        {
            return;
        }

        typeInfo.PolymorphismOptions = new JsonPolymorphismOptions
        {
            TypeDiscriminatorPropertyName = TraceEventKindProperty,
            DerivedTypes =
            {
                new JsonDerivedType(typeof(TraceHitEntry), "hit"),
                new JsonDerivedType(typeof(WaitStartEntry), "waitStart"),
                new JsonDerivedType(typeof(WaitEndEntry), "waitEnd"),
            },
        };
    }
}
