using System.Diagnostics;
using System.Reflection;
using System.Text;

namespace BlazorWasmSample.Pages;

/// <summary>Probe that checks which of the environment APIs that the instrumentation touches at startup can be used in the browser.</summary>
/// <remarks>
/// This page intentionally calls APIs that cannot be used in the browser to see the exception types and messages, so CA1416 (a call not supported on the platform)
/// is not a detection here but the purpose itself. Without the suppression, every call to `System.Diagnostics.Process` gives a warning.
/// </remarks>
#pragma warning disable CA1416
public partial class Probe
{
    private string _result = "(not run)";

    private void OnProbeClicked()
    {
        var report = new StringBuilder();

        Try(report, "Process.GetCurrentProcess().Id", () => Process.GetCurrentProcess().Id.ToString());
        Try(report, "Process.GetCurrentProcess().ProcessName", () => Process.GetCurrentProcess().ProcessName);
        Try(report, "Process.GetCurrentProcess().StartTime", () => Process.GetCurrentProcess().StartTime.ToString("O"));
        Try(report, "Environment.ProcessId", () => Environment.ProcessId.ToString());
        Try(report, "Environment.ProcessPath", () => Environment.ProcessPath ?? "(null)");
        Try(report, "Environment.CommandLine", () => Environment.CommandLine);
        Try(report, "Environment.MachineName", () => Environment.MachineName);
        Try(report, "Environment.CurrentDirectory", () => Environment.CurrentDirectory);
        Try(report, "AppContext.BaseDirectory", () => AppContext.BaseDirectory);
        Try(report, "Assembly.GetEntryAssembly().GetName().Name", () => Assembly.GetEntryAssembly()?.GetName().Name ?? "(null)");

        _result = report.ToString();
    }

    private static void Try(StringBuilder report, string label, Func<string> probe)
    {
        try
        {
            report.AppendLine($"{label} = {probe()}");
        }
        catch (Exception ex)
        {
            report.AppendLine($"{label} !! {ex.GetType().Name}: {ex.Message}");
        }
    }
}
#pragma warning restore CA1416
