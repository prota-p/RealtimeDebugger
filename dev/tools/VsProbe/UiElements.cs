using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Automation;

namespace RealtimeDebugger.VsProbe;

/// <summary>Commands on the elements inside a window, by UI Automation.</summary>
internal static class UiElements
{
    private const int MaxNameLength = 80;

    public static void PrintTree(CommandOptions options)
    {
        var tree = new StringBuilder();
        AppendTree(tree, Root(options), level: 0, maxLevel: options.GetInt("depth", 8));
        if (options.Has("out"))
        {
            var path = options.RequireOutputPath();
            File.WriteAllText(path, tree.ToString());
            Console.WriteLine($"saved {path}");
        }
        else
        {
            Console.Write(tree);
        }
    }

    public static void Wait(CommandOptions options)
    {
        var timeout = TimeSpan.FromSeconds(options.GetInt("timeout", 60));
        var expected = !options.Has("gone");
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < timeout)
        {
            if (Exists(options) == expected)
            {
                Console.WriteLine($"ok ({elapsed.Elapsed.TotalSeconds:0.0} s)");
                return;
            }

            Thread.Sleep(500);
        }

        throw new TimeoutException($"the element did not {(expected ? "appear" : "disappear")} within {timeout.TotalSeconds} s");
    }

    /// <summary>Presses the center of the element with mouse messages to the window. For elements that support no pattern (such as the items of some drop-downs).</summary>
    public static void Click(CommandOptions options)
    {
        var window = WindowInfo.Select(options).Handle;
        var element = Find(options).Current;
        var bounds = element.BoundingRectangle;
        if (bounds.IsEmpty)
        {
            throw new InvalidOperationException($"\"{element.Name}\" has no place on the screen");
        }

        var point = new NativeMethods.Point { X = (int)(bounds.X + (bounds.Width / 2)), Y = (int)(bounds.Y + (bounds.Height / 2)) };
        NativeMethods.ScreenToClient(window, ref point);
        var position = (nint)((point.Y << 16) | (point.X & 0xFFFF));
        const nint LeftButtonHeld = 1;
        NativeMethods.PostMessage(window, NativeMethods.WmMouseMove, 0, position);
        NativeMethods.PostMessage(window, NativeMethods.WmLeftButtonDown, LeftButtonHeld, position);
        NativeMethods.PostMessage(window, NativeMethods.WmLeftButtonUp, 0, position);
        Console.WriteLine($"clicked: \"{element.Name}\" ({point.X},{point.Y})");
    }

    public static void Invoke(CommandOptions options)
    {
        var element = Find(options);

        // Read first: pressing can remove the element (a button that closes its dialog)
        var description = $"{TypeName(element.Current)} \"{element.Current.Name}\"";
        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
        {
            ((InvokePattern)pattern).Invoke();
        }
        else if (element.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
        {
            ((TogglePattern)pattern).Toggle();
        }
        else if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern))
        {
            ((SelectionItemPattern)pattern).Select();
        }
        else if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out pattern))
        {
            ((ExpandCollapsePattern)pattern).Expand();
        }
        else
        {
            var supported = string.Join(", ", element.GetSupportedPatterns().Select(supportedPattern => supportedPattern.ProgrammaticName));
            throw new InvalidOperationException($"{description} supports no pattern to press it (it supports: {supported}). Try click");
        }

        Console.WriteLine($"invoked: {description}");
    }

    public static void Expand(CommandOptions options)
    {
        GetPattern<ExpandCollapsePattern>(options, ExpandCollapsePattern.Pattern).Expand();
        Console.WriteLine("expanded");
    }

    public static void Collapse(CommandOptions options)
    {
        GetPattern<ExpandCollapsePattern>(options, ExpandCollapsePattern.Pattern).Collapse();
        Console.WriteLine("collapsed");
    }

    public static void SetText(CommandOptions options)
    {
        var text = options.Require("text");
        GetPattern<ValuePattern>(options, ValuePattern.Pattern).SetValue(text);
        Console.WriteLine("ok");
    }

    private static T GetPattern<T>(CommandOptions options, AutomationPattern pattern)
        where T : BasePattern =>
        (T)Find(options).GetCurrentPattern(pattern);

    private static AutomationElement Root(CommandOptions options) => AutomationElement.FromHandle(WindowInfo.Select(options).Handle);

    /// <summary>Null when it could not be read this time (the UI was changing or did not answer).</summary>
    private static bool? Exists(CommandOptions options)
    {
        try
        {
            Find(options);
            return true;
        }
        catch (TargetNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is not UsageException)
        {
            return null;
        }
    }

    private static AutomationElement Find(CommandOptions options)
    {
        var condition = ToCondition(options);
        var found = Root(options).FindAll(TreeScope.Descendants, condition);
        var index = options.GetInt("index", 0);
        if (index < 0 || index >= found.Count)
        {
            throw new TargetNotFoundException($"no such element ({found.Count} match, --index {index})");
        }

        if (found.Count > 1 && !options.Has("index"))
        {
            Console.Error.WriteLine($"{found.Count} elements match; using the first (choose with --index)");
        }

        return found[index];
    }

    private static Condition ToCondition(CommandOptions options)
    {
        List<Condition> conditions = [];
        AddIfGiven("name", AutomationElement.NameProperty);
        AddIfGiven("id", AutomationElement.AutomationIdProperty);
        AddIfGiven("class", AutomationElement.ClassNameProperty);
        if (options.Find("type") is { } typeName)
        {
            var type = typeof(ControlType).GetField(typeName)?.GetValue(null) as ControlType
                ?? throw new UsageException($"no such ControlType: {typeName}");
            conditions.Add(new PropertyCondition(AutomationElement.ControlTypeProperty, type));
        }

        return conditions.Count switch
        {
            0 => throw new UsageException("say which element with --name, --id, --class or --type"),
            1 => conditions[0],
            _ => new AndCondition([.. conditions]),
        };

        void AddIfGiven(string key, AutomationProperty property)
        {
            if (options.Find(key) is { } value)
            {
                conditions.Add(new PropertyCondition(property, value));
            }
        }
    }

    private static void AppendTree(StringBuilder tree, AutomationElement element, int level, int maxLevel)
    {
        try
        {
            var current = element.Current;
            if (current.IsOffscreen && level > 0)
            {
                return;
            }

            tree.Append(' ', level * 2).Append($"{TypeName(current)} \"{Shorten(current.Name)}\"");
            if (!string.IsNullOrEmpty(current.AutomationId))
            {
                tree.Append($" id={current.AutomationId}");
            }

            if (!string.IsNullOrEmpty(current.ClassName))
            {
                tree.Append($" class={current.ClassName}");
            }

            var bounds = current.BoundingRectangle;
            if (!bounds.IsEmpty)
            {
                tree.Append($" [{(int)bounds.X},{(int)bounds.Y},{(int)bounds.Width}x{(int)bounds.Height}]");
            }

            tree.Append('\n');
            if (level >= maxLevel)
            {
                return;
            }

            var walker = TreeWalker.ControlViewWalker;
            for (var child = walker.GetFirstChild(element); child is not null; child = walker.GetNextSibling(child))
            {
                AppendTree(tree, child, level + 1, maxLevel);
            }
        }
        catch (ElementNotAvailableException)
        {
            // The element went away while the tree was being read. The rest is still worth printing
        }
    }

    private static string TypeName(AutomationElement.AutomationElementInformation element) =>
        element.ControlType.ProgrammaticName.Replace("ControlType.", "", StringComparison.Ordinal);

    private static string Shorten(string name)
    {
        var line = name.ReplaceLineEndings(" ");
        return line.Length > MaxNameLength ? line[..MaxNameLength] + "…" : line;
    }
}
