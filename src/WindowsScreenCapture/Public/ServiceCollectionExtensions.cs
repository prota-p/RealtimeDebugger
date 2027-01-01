using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.WindowsScreenCapture.Public;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers the <see cref="IScreenshotCapturer"/> based on Windows.Graphics.Capture, with the query a `process` target needs. Called only by the host (Windows desktop).</summary>
    public static IServiceCollection AddWindowsScreenCapture(this IServiceCollection services)
    {
        services.AddSingleton<IScreenshotCapturer, WindowsScreenshotCapturer>();
        services.AddSingleton<IConnectionPeerProcessQuery, WindowsConnectionPeerProcessQuery>();
        return services;
    }
}
