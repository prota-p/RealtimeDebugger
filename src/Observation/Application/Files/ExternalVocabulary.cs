using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RealtimeDebugger.Observation.Application.Files;

/// <summary>Strings of the vocabulary (enums) exposed to external readers. The string is the name in camelCase, or that of <see cref="JsonStringEnumMemberNameAttribute"/> if present.</summary>
/// <remarks>
/// Reading accepts only the strings of the writer (case-sensitive; numbers are not read). What an unknown string is read as is decided by <see cref="ExternalVocabularyEnumConverter"/>.
/// </remarks>
internal static class ExternalVocabulary
{
    /// <summary>String of the value. A value without a name (made from a number) is a mistake of the writer, so this throws.</summary>
    public static string NameOf<TEnum>(TEnum value)
        where TEnum : struct, Enum
        => Names<TEnum>.ByValue.TryGetValue(value, out var name)
            ? name
            : throw new ArgumentOutOfRangeException(nameof(value), value, $"{typeof(TEnum).Name} has no name for the value.");

    /// <summary>Converts a string back to the value. false for an unknown string or null.</summary>
    public static bool TryParse<TEnum>(string? name, out TEnum value)
        where TEnum : struct, Enum
    {
        if (name != null && Names<TEnum>.ByName.TryGetValue(name, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>The value that unknown strings are read as (the value named <c>Unspecified</c>; the enum decides the string to write). null if there is none.</summary>
    public static TEnum? UnspecifiedOf<TEnum>()
        where TEnum : struct, Enum
        => Names<TEnum>.Unspecified;

    private static class Names<TEnum>
        where TEnum : struct, Enum
    {
        public static readonly IReadOnlyDictionary<TEnum, string> ByValue;
        public static readonly IReadOnlyDictionary<string, TEnum> ByName;
        public static readonly TEnum? Unspecified;

        static Names()
        {
            var byValue = new Dictionary<TEnum, string>();
            var byName = new Dictionary<string, TEnum>(StringComparer.Ordinal);
            foreach (var field in typeof(TEnum).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var value = (TEnum)field.GetValue(null)!;
                var name = field.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name
                    ?? JsonNamingPolicy.CamelCase.ConvertName(field.Name);
                byValue.TryAdd(value, name);
                byName.Add(name, value);
                if (field.Name == "Unspecified")
                {
                    Unspecified = value;
                }
            }

            ByValue = byValue;
            ByName = byName;
        }
    }
}

/// <summary>Reads and writes the vocabulary (enums) of files exposed to external readers, using the strings of <see cref="ExternalVocabulary"/>.</summary>
/// <remarks>
/// An unknown string (including numbers and values of another type) is read as <c>Unspecified</c> if the enum has it; otherwise <see cref="JsonException"/>
/// (the caller counts the row or file as unreadable). Even for an optional field (Nullable), an unknown string is never read as "the field is absent".
/// </remarks>
internal sealed class ExternalVocabularyEnumConverter : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert)
        => typeToConvert.IsEnum || Nullable.GetUnderlyingType(typeToConvert)?.IsEnum == true;

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
        => Nullable.GetUnderlyingType(typeToConvert) is { } underlying
            ? (JsonConverter)Activator.CreateInstance(typeof(OptionalConverter<>).MakeGenericType(underlying))!
            : (JsonConverter)Activator.CreateInstance(typeof(RequiredConverter<>).MakeGenericType(typeToConvert))!;

    private static TEnum ReadKnown<TEnum>(ref Utf8JsonReader reader)
        where TEnum : struct, Enum
    {
        if (reader.TokenType == JsonTokenType.String && ExternalVocabulary.TryParse<TEnum>(reader.GetString(), out var value))
        {
            return value;
        }

        // Skip a value that is not a string (object, array) before falling back (puts the read position at the end of the value).
        reader.Skip();
        return ExternalVocabulary.UnspecifiedOf<TEnum>() ?? throw new JsonException($"An unknown {typeof(TEnum).Name} value.");
    }

    private sealed class RequiredConverter<TEnum> : JsonConverter<TEnum>
        where TEnum : struct, Enum
    {
        public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => ReadKnown<TEnum>(ref reader);

        public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
            => writer.WriteStringValue(ExternalVocabulary.NameOf(value));
    }

    private sealed class OptionalConverter<TEnum> : JsonConverter<TEnum?>
        where TEnum : struct, Enum
    {
        public override TEnum? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.TokenType == JsonTokenType.Null ? null : ReadKnown<TEnum>(ref reader);

        public override void Write(Utf8JsonWriter writer, TEnum? value, JsonSerializerOptions options)
        {
            if (value is { } known)
            {
                writer.WriteStringValue(ExternalVocabulary.NameOf(known));
            }
            else
            {
                writer.WriteNullValue();
            }
        }
    }
}
