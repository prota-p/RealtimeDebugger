using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.SourceScan;

namespace RealtimeDebugger.Tests.Architecture.Logging;

/// <summary>
/// Only the outermost host decides the output destination of logs (where, at what level, in what format).
/// </summary>
/// <remarks>
/// Divides the code forms that create an output destination into 3 kinds, and holds the files allowed to write each kind as tables. When one is added to a table,
/// humans and AI confirm that the added place does not output lines that bypass the level of the host and the escaping of control characters.
/// </remarks>
public partial class LogOutputConventionTests
{
    /// <summary>Files allowed to touch Serilog (the library of output destinations).</summary>
    private static readonly string[] SerilogAllowlist =
    [
        // Debugger host: where the output destination is built, and the processing inserted into it
        "src/Hosts/App/DebuggerApp.cs",
        "src/Hosts/App/RealtimeDebugger.Hosts.App.csproj",
        "src/Hosts/App/Services/LogControlCharacterEscaper.cs",
    ];

    /// <summary>Files allowed to build a host or a logger factory.</summary>
    private static readonly string[] HostBuilderAllowlist =
    [
        "src/Hosts/App/DebuggerApp.cs",
        // Server inside Observation: builds a host, but has no output destination (HostsBuiltInLibraries below)
        "src/Observation/Infrastructure/Messaging/KestrelWebSocketServer.cs",
        // Rewriter: a tool that runs only at build time, and is itself the outermost
        "src/Transformation/Program.cs",
    ];

    /// <summary>Files allowed to write directly to the terminal (things that are not logs: how to use, how to stop, the URL to open, diagnostics that MSBuild reads).</summary>
    private static readonly string[] ConsoleAllowlist =
    [
        "src/Hosts/App/DebuggerApp.cs",
        "src/Hosts/App/Program.cs",
        "src/Transformation/Program.cs",
        // Instrumentation runtime: an exception to the rule (host.md). There is no outer host inside the debuggee, so it writes to standard output only when requested by an environment variable
        "src/Instrumentation/Infrastructure/Logger/ConsoleInstrumentationLogSink.cs",
    ];

    /// <summary>Files that build a host inside a library. They remove the default output destinations and use the factory they receive.</summary>
    private static readonly string[] HostsBuiltInLibraries = ["src/Observation/Infrastructure/Messaging/KestrelWebSocketServer.cs"];

    private const string ClearsDefaultProviders = "ClearProviders()";

    [Fact]
    public void LogOutput_ShouldBeBuiltOnlyInAllowlistedFiles()
    {
        var root = FindRepositoryRoot();
        var source = Path.Combine(root, "src");
        var code = EnumerateFiles(source, "*.cs").Concat(EnumerateFiles(source, "*.razor")).ToList();
        var projects = EnumerateFiles(source, "*.csproj").ToList();
        ScanGuard.EnsureNotEmpty(code.Count, ".cs / .razor files in src");
        ScanGuard.EnsureNotEmpty(projects.Count, ".csproj files in src");

        var serilog = FilesMatching(root, code.Concat(projects), SerilogPattern()).ToList();
        var hostBuilders = FilesMatching(root, code, HostBuilderPattern()).ToList();
        var console = FilesMatching(root, code, ConsolePattern()).ToList();

        var violations = serilog.Except(SerilogAllowlist).Select(path => $"{path} (Serilog)")
            .Concat(hostBuilders.Except(HostBuilderAllowlist).Select(path => $"{path} (builds a host or a logger factory)"))
            .Concat(console.Except(ConsoleAllowlist).Select(path => $"{path} (writes directly to the terminal)"))
            .Concat(HostsBuiltInLibraries
                .Where(path => !File.ReadAllText(Path.Combine(root, path)).Contains(ClearsDefaultProviders, StringComparison.Ordinal))
                .Select(path => $"{path} (the default outputs are not removed: missing {ClearsDefaultProviders})"))
            .ToList();

        // The allowlists point to places that exist (a rename or removal does not leave only the table)
        Assert.Equal(SerilogAllowlist.Order(StringComparer.Ordinal), serilog.Intersect(SerilogAllowlist).Order(StringComparer.Ordinal));
        Assert.Equal(HostBuilderAllowlist.Order(StringComparer.Ordinal), hostBuilders.Intersect(HostBuilderAllowlist).Order(StringComparer.Ordinal));
        Assert.Equal(ConsoleAllowlist.Order(StringComparer.Ordinal), console.Intersect(ConsoleAllowlist).Order(StringComparer.Ordinal));

        var identity = ArchitecturePolicies.Logging.OutputIsOwnedByHost;
        Assert.True(
            violations.Count == 0,
            $"[{identity.Id}] {identity.Description}\n" +
            $"Violations:\n{string.Join("\n", violations.Order(StringComparer.Ordinal).Select(violation => "  " + violation))}\n" +
            $"Rule: search the documents for {identity.Id} to read the rule\n" +
            $"Fix: {identity.FixGuidance}");
    }

    private static IEnumerable<string> FilesMatching(string root, IEnumerable<string> files, Regex pattern) =>
        files.Where(path => pattern.IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'));

    [GeneratedRegex(@"\bSerilog\b")]
    private static partial Regex SerilogPattern();

    /// <summary>Building that brings in default output destinations (hosts), and creation of a factory that output destinations can be added to.</summary>
    [GeneratedRegex(@"\bHost\s*\.\s*Create(Default|Application|Empty)\w*Builder\b|\bWebApplication\s*\.\s*Create\w*\b|\bWebHost\s*\.\s*Create\w*\b|\bLoggerFactory\s*\.\s*Create\b|\bnew\s+LoggerFactory\s*\(")]
    private static partial Regex HostBuilderPattern();

    [GeneratedRegex(@"\bConsole\s*\.\s*(Out|Error|Write|WriteLine)\b")]
    private static partial Regex ConsolePattern();
}
