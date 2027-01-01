using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;

namespace RealtimeDebugger.Tests.Integration.ControlApi;

/// <summary>
/// The list of Control API endpoints. Enumerates what <see cref="ControlApiEndpointHandler"/> registered, so an added endpoint automatically enters all the convention tests.
/// Uses only the registration, so the target of the operations (orchestrator) is not needed.
/// </summary>
internal static class ControlApiEndpointCatalog
{
    public static IReadOnlyList<(string Method, RoutePattern Pattern)> Enumerate()
    {
        var app = WebApplication.CreateSlimBuilder().Build();
        new ControlApiEndpointHandler(null!, uiUrl: null).Map(app);

        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            // The only one without a method is the catch-all for endpoints that do not exist (`/api/{**rest}`), which is not an endpoint (ControlApiConventionTests checks it separately).
            .Where(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>() is not null)
            .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods
                .Select(method => (method, endpoint.RoutePattern)))
            .ToArray();
    }

    /// <summary>The path with its parameters filled in by <paramref name="argument"/> (parameter name → value).</summary>
    public static string Fill(RoutePattern pattern, Func<string, string> argument)
        => "/" + string.Join("/", pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternParameterPart parameter => argument(parameter.Name),
            _ => throw new InvalidOperationException($"Unexpected route part: {part}"),
        }))));
}
