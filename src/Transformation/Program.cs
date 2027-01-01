using Microsoft.Extensions.Logging;
using RealtimeDebugger.Transformation.Public;

namespace RealtimeDebugger.Transformation;

/// <summary>CLI entry: a thin wrapper that only converts the arguments to a <see cref="BuildOutputInstrumentationRequest"/> and calls <see cref="AssemblyInstrumentationFacade.InstrumentBuildOutput"/>.</summary>
/// <remarks>
/// Warnings and failures are written to standard output in the canonical MSBuild format (<c>origin : warning CODE : text</c>). Exec picks them up as warnings / errors of the build.
/// A failure that the rewriter reports itself stops the build with <see cref="ReportedFailure"/>. The callers (the MSBuild targets, the ILPostProcessor of Unity)
/// read any other exit code ≠ 0 as "the ahead-of-time build could not run here" and run the IL build with <c>dotnet</c> instead, so this code must stay
/// apart from the ones a shell or the OS returns when a program cannot start (1, 3, 126, 127 and the like).
/// </remarks>
internal static class Program
{
    private const string Origin = "RealtimeDebugger.Transformation";

    private const int ReportedFailure = 70;

    static int Main(string[] args)
    {
        using var loggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
        var logger = loggerFactory.CreateLogger(Origin);

        // Reads a sequence of "--key value". Only --exclude can be written multiple times (for other arguments with the same key, the last wins. Unknown keys are ignored)
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var excludes = new List<string>();
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--exclude")
            {
                excludes.Add(args[++i]);
            }
            else if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                options[args[i]] = args[++i];
            }
        }

        string[] required = ["--assembly", "--pdb", "--runtime", "--references", "--project", "--projectname"];
        if (required.FirstOrDefault(key => !options.ContainsKey(key)) is { } missing)
        {
            Console.WriteLine($"{Origin} : error RTDG0001 : Missing argument {missing}. Usage: RealtimeDebugger.Transformation --assembly <dll> --pdb <pdb> --runtime <RealtimeDebugger.Instrumentation.dll> --references <referencelist.txt> --project <projectDir> [--exclude <dir>]... --projectname <name> [--stablekey-suffix <segment>] [--embed-source-snapshot true|false] [--execution-nodes true|false] [--build-id <guid>]");
            return ReportedFailure;
        }

        var embedSourceSnapshot = true;
        if (options.TryGetValue("--embed-source-snapshot", out var embedValue) && !bool.TryParse(embedValue, out embedSourceSnapshot))
        {
            Console.WriteLine($"{Origin} : error RTDG0001 : --embed-source-snapshot must be true or false (RtdbEmbedSourceSnapshot): {embedValue}");
            return ReportedFailure;
        }

        var executionNodes = true;
        if (options.TryGetValue("--execution-nodes", out var nodesValue) && !bool.TryParse(nodesValue, out executionNodes))
        {
            Console.WriteLine($"{Origin} : error RTDG0001 : --execution-nodes must be true or false (RtdbExecutionNodes): {nodesValue}");
            return ReportedFailure;
        }

        Guid? buildId = null;
        if (options.TryGetValue("--build-id", out var buildIdValue))
        {
            if (!Guid.TryParse(buildIdValue, out var parsed))
            {
                Console.WriteLine($"{Origin} : error RTDG0001 : --build-id must be a GUID: {buildIdValue}");
                return ReportedFailure;
            }

            buildId = parsed;
        }

        var request = new BuildOutputInstrumentationRequest(
            options["--assembly"],
            options["--pdb"],
            options["--runtime"],
            options["--references"],
            options["--project"],
            excludes,
            options["--projectname"],
            options.GetValueOrDefault("--stablekey-suffix"),
            embedSourceSnapshot,
            executionNodes,
            buildId);

        try
        {
            var result = AssemblyInstrumentationFacade.InstrumentBuildOutput(request);
            foreach (var warning in result.Warnings)
            {
                Console.WriteLine($"{Origin} : warning RTDG0002 : {warning}");
            }

            switch (result.Outcome)
            {
                case BuildOutputInstrumentationOutcome.Instrumented:
                    var map = result.Map!;
                    logger.LogInformation(
                        "Instrumented {AssemblyPath}: {FileCount} file(s), {StatementCount} statement(s).",
                        request.AssemblyPath, map.FileMappings.Count, map.StatementMappings.Count);
                    if (result.DroppedVariableCount > 0)
                    {
                        logger.LogInformation(
                            "{Count} variable(s) were left out of Locals: their types could not be checked in the references.",
                            result.DroppedVariableCount);
                    }

                    if (map.LoopUnanalyzedEntryStatementIds.Count > 0)
                    {
                        logger.LogInformation(
                            "{Count} method(s) have loops whose iterations are not counted: their loop structure could not be analyzed.",
                            map.LoopUnanalyzedEntryStatementIds.Count);
                    }

                    if (map.ProjectStableKey.Length == 0)
                    {
                        logger.LogWarning(
                            "No .rtd/ marker directory was found above {ProjectDirectory}. ProjectStableKey will be empty and this project cannot be addressed by configuration files.",
                            request.ProjectDirectory);
                    }

                    break;
                case BuildOutputInstrumentationOutcome.AlreadyInstrumented:
                    logger.LogInformation("Already instrumented: {AssemblyPath}.", request.AssemblyPath);
                    break;
                case BuildOutputInstrumentationOutcome.NoStatements:
                    logger.LogInformation("No statements to instrument: {AssemblyPath}. The assembly was left as compiled.", request.AssemblyPath);
                    break;
            }

            return 0;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Instrumentation failed: {AssemblyPath}", request.AssemblyPath);
            Console.WriteLine($"{Origin} : error RTDG0003 : Instrumentation failed for {request.AssemblyPath}: {ex.Message}");
            return ReportedFailure;
        }
    }
}
