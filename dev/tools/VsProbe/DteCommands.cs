using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace RealtimeDebugger.VsProbe;

/// <summary>
/// Commands through DTE, the automation object of Visual Studio. It is called late-bound (<c>dynamic</c>), so no interop package is needed.
/// Read everything before printing: a call rejected in the middle starts the command over.
/// </summary>
internal static class DteCommands
{
    private const string BuildPaneGuid = "{1BD8A850-02D1-11D1-BEE7-00A0C913D1F8}";
    private const string OutputWindowKind = "{34E76E81-EE4A-11D0-AE2E-00A0C90FFFC3}";
    private const string SolutionFolderKind = "{66A26720-8FB5-11D2-AA7E-00C04F688DDE}";
    private const int BreakWhenTrue = 1;
    private const int EvaluationTimeoutMilliseconds = 3000;

    public static void Open(CommandOptions options)
    {
        var file = RequireFile(options, "file");
        dynamic dte = Connect(options);
        if (Path.GetExtension(file).ToLowerInvariant() is ".sln" or ".slnx")
        {
            dte.Solution.Open(file);
        }
        else
        {
            dte.ItemOperations.OpenFile(file);
        }

        Console.WriteLine("ok");
    }

    public static void SetStartupProject(CommandOptions options)
    {
        var name = options.Require("project");
        dynamic dte = Connect(options);
        List<(string Name, string UniqueName)> projects = [];
        foreach (dynamic project in dte.Solution.Projects)
        {
            CollectProjects(project, projects);
        }

        var uniqueName = projects.FirstOrDefault(project => string.Equals(project.Name, name, StringComparison.OrdinalIgnoreCase)).UniqueName
            ?? throw new TargetNotFoundException(
                $"no project is named \"{name}\" (loaded now: {string.Join(", ", projects.Select(project => project.Name))})");
        dte.Solution.SolutionBuild.StartupProjects = uniqueName;
        Console.WriteLine($"startup project: {uniqueName}");
    }

    public static void PrintConfigurations(CommandOptions options)
    {
        dynamic build = Connect(options).Solution.SolutionBuild;
        string active = Describe(build.ActiveConfiguration);
        List<string> configurations = [];
        foreach (dynamic configuration in build.SolutionConfigurations)
        {
            configurations.Add(Describe(configuration));
        }

        Console.WriteLine($"active: {active}");
        foreach (var configuration in configurations)
        {
            Console.WriteLine(configuration);
        }

        static string Describe(object configuration)
        {
            var named = (ISolutionConfiguration2)configuration;
            return $"{named.Name}|{named.PlatformName}";
        }
    }

    public static void PrintOutput(CommandOptions options)
    {
        dynamic dte = Connect(options);
        List<(string Name, string Guid, dynamic Pane)> panes = [];
        foreach (dynamic pane in dte.Windows.Item(OutputWindowKind).Object.OutputWindowPanes)
        {
            panes.Add(((string)pane.Name, (string)pane.Guid, pane));
        }

        var names = string.Join(", ", panes.Select(pane => pane.Name));
        var requested = options.Find("pane");

        // Pane names are localized, so the default is found by its id
        var selected = requested is null
            ? panes.FirstOrDefault(pane => string.Equals(pane.Guid, BuildPaneGuid, StringComparison.OrdinalIgnoreCase))
            : panes.FirstOrDefault(pane => pane.Name.Contains(requested, StringComparison.OrdinalIgnoreCase));
        if (selected.Pane is null && requested is not null)
        {
            throw new TargetNotFoundException($"no pane has \"{requested}\" in its name (panes: {names})");
        }

        var text = "";
        if (selected.Pane is not null)
        {
            // A pane has no text document until it is shown once (reading it fails with E_FAIL)
            selected.Pane.Activate();
            dynamic document = selected.Pane.TextDocument;
            text = (string)document.StartPoint.CreateEditPoint().GetText(document.EndPoint);
        }

        if (requested is null)
        {
            Console.WriteLine($"panes: {names}");
        }

        if (options.Has("out"))
        {
            var path = options.RequireOutputPath();
            File.WriteAllText(path, text);
            Console.WriteLine($"saved {path}");
        }
        else
        {
            Console.WriteLine(text);
        }
    }

    public static void Debug(CommandOptions options)
    {
        const string Actions = "start|stop|break|continue|stepover|stepinto";
        dynamic debugger = Connect(options).Debugger;
        const bool WaitForBreak = false;
        switch (options.FirstPositional)
        {
            case "start" or "continue":
                debugger.Go(WaitForBreak);
                break;
            case "stop":
                debugger.Stop(WaitForBreak);
                break;
            case "break":
                debugger.Break(WaitForBreak);
                break;
            case "stepover":
                debugger.StepOver(WaitForBreak);
                break;
            case "stepinto":
                debugger.StepInto(WaitForBreak);
                break;
            default:
                throw new UsageException($"debug takes one of {Actions}");
        }

        Console.WriteLine("ok");
    }

    public static void AddBreakpoint(CommandOptions options)
    {
        var file = RequireFile(options, "file");
        var line = options.RequireInt("line");
        dynamic breakpoints = Connect(options).Debugger.Breakpoints;
        if (options.Find("cond") is { } condition)
        {
            breakpoints.Add("", file, line, 1, condition, BreakWhenTrue);
        }
        else
        {
            breakpoints.Add("", file, line);
        }

        Console.WriteLine("ok");
    }

    public static void Evaluate(CommandOptions options)
    {
        var text = options.Require("expr");
        dynamic result = Connect(options).Debugger.GetExpression(text, true, EvaluationTimeoutMilliseconds);

        // Retried apart from the evaluation, which must not run twice (the expression may have side effects)
        BusyRetry.Run(() => Console.WriteLine($"{result.Name} = {result.Value} ({result.Type})"));
    }

    /// <summary>Replaces the whole text in the editor and saves it, so that Visual Studio sees an edit made by typing and not a file changed from outside.</summary>
    public static void ReplaceCode(CommandOptions options)
    {
        var file = RequireFile(options, "file");
        var text = options.Find("text") ?? File.ReadAllText(options.Require("from"));
        dynamic document = Connect(options).ItemOperations.OpenFile(file).Document;
        dynamic content = document.Object("TextDocument");
        dynamic start = content.StartPoint.CreateEditPoint();
        start.Delete(content.EndPoint);
        start.Insert(text.ReplaceLineEndings("\r\n"));
        document.Save();
        Console.WriteLine("ok");
    }

    public static void MoveCaret(CommandOptions options)
    {
        var (line, column) = (options.RequireInt("line"), options.RequireInt("col"));
        Connect(options).ActiveDocument.Selection.MoveToLineAndOffset(line, column, false);
        Console.WriteLine("ok");
    }

    public static void Execute(CommandOptions options)
    {
        Connect(options).ExecuteCommand(options.Require("cmd"), options.Find("arg") ?? "");
        Console.WriteLine("ok");
    }

    public static void ListCommands(CommandOptions options)
    {
        var part = options.Find("like") ?? "";
        List<string> lines = [];
        foreach (dynamic command in Connect(options).Commands)
        {
            string name = command.Name;
            if (name.Contains(part, StringComparison.OrdinalIgnoreCase))
            {
                lines.Add($"{name}\t{((bool)command.IsAvailable ? "available" : "unavailable")}");
            }
        }

        lines.ForEach(Console.WriteLine);
    }

    private static void CollectProjects(dynamic project, List<(string Name, string UniqueName)> projects)
    {
        if (!string.Equals((string)project.Kind, SolutionFolderKind, StringComparison.OrdinalIgnoreCase))
        {
            projects.Add(((string)project.Name, (string)project.UniqueName));
            return;
        }

        foreach (dynamic item in project.ProjectItems)
        {
            // Null for a plain file in the solution folder
            if (item.SubProject is { } child)
            {
                CollectProjects(child, projects);
            }
        }
    }

    private static string RequireFile(CommandOptions options, string key)
    {
        var path = Path.GetFullPath(options.Require(key));
        return File.Exists(path) ? path : throw new UsageException($"--{key} does not exist: {path}");
    }

    /// <summary>Visual Studio registers its DTE in the Running Object Table as <c>!VisualStudio.DTE.&lt;version&gt;:&lt;pid&gt;</c>.</summary>
    private static dynamic Connect(CommandOptions options)
    {
        var pid = options.Pid;
        NativeMethods.GetRunningObjectTable(0, out var table);
        NativeMethods.CreateBindCtx(0, out var context);
        table.EnumRunning(out var monikers);
        var moniker = new IMoniker[1];
        while (monikers.Next(1, moniker, 0) == 0)
        {
            moniker[0].GetDisplayName(context, null, out var name);
            if (name.StartsWith("!VisualStudio.DTE.", StringComparison.Ordinal) && name.EndsWith($":{pid}", StringComparison.Ordinal))
            {
                table.GetObject(moniker[0], out var dte);
                return dte;
            }
        }

        throw new TargetNotFoundException($"process {pid} has not registered its DTE (still starting, or stopped at a first-run dialog)");
    }

    /// <summary>The part of EnvDTE80.SolutionConfiguration2 used here. Late binding reaches only the first version of the interface, which has no platform.</summary>
    [ComImport]
    [Guid("1099AAA6-4169-430D-9F57-0B4C76624B3B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface ISolutionConfiguration2
    {
        [DispId(0)]
        string Name { get; }

        [DispId(10)]
        string PlatformName { get; }
    }
}
