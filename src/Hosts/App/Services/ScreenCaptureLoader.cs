using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.DependencyInjection;

namespace RealtimeDebugger.Hosts.App.Services;

/// <summary>Loads and registers the OS-specific capture implementation at startup, if it is bundled.</summary>
/// <remarks>
/// <para>
/// The host is a single <c>net10.0</c> and cannot reference the capture (<c>net10.0-windows</c>) at compile time (a dotnet tool does not accept a TFM with an OS).
/// The capture is always bundled as <c>capture/</c> regardless of the OS (<c>RtdBundleWindowsScreenCapture</c> in the csproj), and loaded only when started on Windows.
/// </para>
/// <para>
/// It is loaded into the default <see cref="AssemblyLoadContext"/>. If loaded into another context, there would be two types of the Observation port (<c>IScreenshotCapturer</c>),
/// and Observation would not see it even if registered. Only dependencies the host does not have (the WinRT projection, Vortice) are taken from the same folder.
/// </para>
/// </remarks>
internal static class ScreenCaptureLoader
{
    private const string CaptureDirectoryName = "capture";
    private const string WindowsAssemblyName = "RealtimeDebugger.WindowsScreenCapture";
    private const string WindowsRegistrationType = "RealtimeDebugger.WindowsScreenCapture.Public.ServiceCollectionExtensions";
    private const string WindowsRegistrationMethod = "AddWindowsScreenCapture";

    /// <summary>Returns what was loaded if it could be loaded and registered. null if it is not bundled or the OS does not match (no capture).</summary>
    public static string? TryAdd(IServiceCollection services)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, CaptureDirectoryName);
        var assemblyPath = Path.Combine(directory, WindowsAssemblyName + ".dll");
        if (!OperatingSystem.IsWindows() || !File.Exists(assemblyPath))
        {
            return null;
        }

        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var candidate = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
        };

        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
        var register = assembly.GetType(WindowsRegistrationType, throwOnError: true)!
            .GetMethod(WindowsRegistrationMethod, BindingFlags.Public | BindingFlags.Static, [typeof(IServiceCollection)])
            ?? throw new MissingMethodException(WindowsRegistrationType, WindowsRegistrationMethod);
        register.Invoke(null, [services]);

        return assemblyPath;
    }
}
