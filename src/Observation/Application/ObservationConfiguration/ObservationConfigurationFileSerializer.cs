using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RealtimeDebugger.Observation.Application.ObservationConfiguration;

/// <summary>Converts between the configuration files (documents with a version) and the configuration model of the Domain. Strict JSON.</summary>
/// <remarks>
/// There are two kinds of files: Observation Sets (one file per set; the file name holds the id) and the configuration outside the sets (one file for the current set, one for `Screenshot`).
/// <see cref="ObservationConfigurationDocumentMapper"/> owns the JSON shape; this adds only the version wrapper and the strict lexical rules.
/// </remarks>
internal static class ObservationConfigurationFileSerializer
{
    public const int SupportedVersion = 2;

    public const int SupportedOutsideSetsVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        // Do not escape non-ASCII to \uXXXX, so that Japanese can be written in names, notes, and statement text (humans read the files too).
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(ObservationSet set)
    {
        ArgumentNullException.ThrowIfNull(set);

        var document = ObservationConfigurationDocumentMapper.ToDocument(set);
        var file = new SetFileDocument(SupportedVersion, document.Name, document.Note, document.Rows);
        return JsonSerializer.Serialize(file, Options) + Environment.NewLine;
    }

    public static ReadResult<ObservationSet> Deserialize(string setId, string content)
    {
        ArgumentNullException.ThrowIfNull(setId);
        ArgumentNullException.ThrowIfNull(content);

        var location = ObservationConfigurationValidator.SetLocation(setId);
        SetFileDocument? file;
        try
        {
            file = JsonSerializer.Deserialize<SetFileDocument>(content, Options);
        }
        catch (JsonException ex)
        {
            return ReadResult<ObservationSet>.Unreadable(Unreadable(location, content, SupportedVersion, ex));
        }

        if (file == null)
        {
            return ReadResult<ObservationSet>.Unreadable($"{location}: invalid JSON: document is null");
        }

        if (file.Version != SupportedVersion)
        {
            return ReadResult<ObservationSet>.Unreadable(
                $"{location}: unsupported version: {file.Version?.ToString() ?? "(missing)"} (expected {SupportedVersion})");
        }

        var document = new ObservationSetDocument(file.Name, file.Note, file.Rows);
        return ObservationConfigurationDocumentMapper.TryToSet(setId, document, out var set, out var error)
            ? ReadResult<ObservationSet>.Read(set)
            : ReadResult<ObservationSet>.Unreadable(error);
    }

    /// <summary>Writes which set is the current set.</summary>
    public static string SerializeCurrentSet(AcceptedObservationConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var file = new CurrentSetFileDocument(SupportedOutsideSetsVersion, configuration.CurrentSetId);
        return JsonSerializer.Serialize(file, Options) + Environment.NewLine;
    }

    /// <summary>Reads the id of the current set. Whether it points to an existing set is decided when the caller assembles the whole (if not, <see cref="ObservationSet.DefaultId"/>).</summary>
    public static ReadResult<string> DeserializeCurrentSet(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        const string Location = "current-set";
        var read = ReadOutsideSets<CurrentSetFileDocument>(Location, content, file => file.Version);
        return read.TryGetValue(out var file)
            ? ReadResult<string>.Read(file.CurrentSet ?? ObservationSet.DefaultId)
            : ReadResult<string>.Unreadable(read.Reason);
    }

    /// <summary>Writes the `Screenshot` of each project.</summary>
    public static string SerializeScreenshots(AcceptedObservationConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var file = new ScreenshotsFileDocument(
            SupportedOutsideSetsVersion,
            ObservationConfigurationDocumentMapper.ToDocuments(configuration.Screenshots));
        return JsonSerializer.Serialize(file, Options) + Environment.NewLine;
    }

    /// <summary>Reads the `Screenshot` of each project.</summary>
    public static ReadResult<IReadOnlyList<ScreenshotEntry>> DeserializeScreenshots(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        const string Location = "screenshots";
        var read = ReadOutsideSets<ScreenshotsFileDocument>(Location, content, file => file.Version);
        if (!read.TryGetValue(out var file))
        {
            return ReadResult<IReadOnlyList<ScreenshotEntry>>.Unreadable(read.Reason);
        }

        var screenshots = new List<ScreenshotEntry>();
        foreach (var (projectStableKey, document) in file.Screenshots ?? new Dictionary<string, ScreenshotDocument>())
        {
            if (!ObservationConfigurationDocumentMapper.TryToScreenshot(
                    projectStableKey, document, ObservationConfigurationValidator.ScreenshotLocation(projectStableKey), out var entry, out var error))
            {
                return ReadResult<IReadOnlyList<ScreenshotEntry>>.Unreadable(error);
            }

            screenshots.Add(entry);
        }

        return ReadResult<IReadOnlyList<ScreenshotEntry>>.Read(screenshots);
    }

    private static ReadResult<TDocument> ReadOutsideSets<TDocument>(string location, string content, Func<TDocument, int?> versionOf)
        where TDocument : class
    {
        TDocument? file;
        try
        {
            file = JsonSerializer.Deserialize<TDocument>(content, Options);
        }
        catch (JsonException ex)
        {
            return ReadResult<TDocument>.Unreadable(Unreadable(location, content, SupportedOutsideSetsVersion, ex));
        }

        if (file == null)
        {
            return ReadResult<TDocument>.Unreadable($"{location}: invalid JSON: document is null");
        }

        return versionOf(file) == SupportedOutsideSetsVersion
            ? ReadResult<TDocument>.Read(file)
            : ReadResult<TDocument>.Unreadable(
                $"{location}: unsupported version: {versionOf(file)?.ToString() ?? "(missing)"} (expected {SupportedOutsideSetsVersion})");
    }

    /// <summary>Reason why it could not be read. Unknown fields are rejected (misspellings are not silently skipped), so a file of a different version is reported as a version difference before a field error.</summary>
    private static string Unreadable(string location, string content, int supportedVersion, JsonException error)
    {
        var invalid = $"{location}: invalid JSON: {error.Message}";
        try
        {
            using var document = JsonDocument.Parse(content);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.Number
                && version.TryGetInt32(out var number)
                && number != supportedVersion
                    ? $"{location}: unsupported version: {number} (expected {supportedVersion})"
                    : invalid;
        }
        catch (JsonException)
        {
            return invalid;
        }
    }

    /// <summary>The whole of `config/observation/sets/&lt;id&gt;.json`. The fields are the same as <see cref="ObservationSetDocument"/>; only version is added.</summary>
    /// <param name="Version">If there is a file of a different version, the debugger starts with no configuration.</param>
    /// <param name="Name">Same as the id if omitted.</param>
    /// <param name="Note">A memo for humans.</param>
    /// <param name="Rows">In the file, <c>anchor</c> is required.</param>
    [Governance.ExternalShape]
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record SetFileDocument(
        int? Version,
        string? Name,
        string? Note,
        IReadOnlyList<ObservationSetRowDocument>? Rows);

    /// <summary>The whole of `config/observation/current-set.json`. While the current set is <c>default</c>, there is no file.</summary>
    /// <param name="Version">If there is a file of a different version, the debugger starts with no configuration.</param>
    /// <param name="CurrentSet">Id of the current set. <c>default</c> if omitted or if there is no set with that id.</param>
    [Governance.ExternalShape]
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record CurrentSetFileDocument(
        int? Version,
        string? CurrentSet);

    /// <summary>The whole of `config/observation/screenshots.json`. While there is no `Screenshot`, there is no file.</summary>
    /// <param name="Version">If there is a file of a different version, the debugger starts with no configuration.</param>
    /// <param name="Screenshots">Key of the project → the intent to capture its screen.</param>
    [Governance.ExternalShape]
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record ScreenshotsFileDocument(
        int? Version,
        IReadOnlyDictionary<string, ScreenshotDocument>? Screenshots);
}
