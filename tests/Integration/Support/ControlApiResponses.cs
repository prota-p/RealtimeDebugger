using System.Net.Http.Json;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;

namespace RealtimeDebugger.Tests.Integration.Support;

/// <summary>Reads the bodies of the Control API's responses with the product's JSON options.</summary>
internal static class ControlApiResponses
{
    public static async Task<T> ReadRequiredAsync<T>(HttpResponseMessage response, CancellationToken ct)
        where T : class
        => await response.Content.ReadFromJsonAsync<T>(ControlApiJson.Options, ct)
           ?? throw new InvalidDataException($"Control API returned an empty {typeof(T).Name} body.");
}
