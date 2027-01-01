using System.Globalization;
using System.IO;

namespace RealtimeDebugger.VsProbe;

/// <summary>The options of one command line. An option followed by another option (or by nothing) is a switch without a value.</summary>
internal sealed class CommandOptions
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly List<string> _positional = [];

    public int Pid => RequireInt("pid");

    public string? FirstPositional => _positional.FirstOrDefault();

    public static CommandOptions Parse(string[] args)
    {
        var options = new CommandOptions();
        for (var index = 0; index < args.Length; index++)
        {
            if (!IsOption(args[index]))
            {
                options._positional.Add(args[index]);
                continue;
            }

            var hasValue = index + 1 < args.Length && !IsOption(args[index + 1]);
            var key = args[index][2..];
            options._values[key] = hasValue ? args[++index] : "";
        }

        return options;

        static bool IsOption(string arg) => arg.StartsWith("--", StringComparison.Ordinal);
    }

    public bool Has(string key) => _values.ContainsKey(key);

    public string? Find(string key) => _values.GetValueOrDefault(key);

    public string Require(string key) => Find(key) ?? throw new UsageException($"--{key} is required");

    public int RequireInt(string key) => ParseInt(key, Require(key));

    public int GetInt(string key, int defaultValue) => Find(key) is { } value ? ParseInt(key, value) : defaultValue;

    /// <summary>The full path of the file to write (<c>--out</c>), with its folder created.</summary>
    public string RequireOutputPath()
    {
        var path = Path.GetFullPath(Require("out"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    private static int ParseInt(string key, string value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new UsageException($"--{key} is not a number: {value}");
}

/// <summary>The command line is wrong. Trying again does not help.</summary>
internal sealed class UsageException(string message) : Exception(message);

/// <summary>The window or element is not there (yet).</summary>
internal sealed class TargetNotFoundException(string message) : Exception(message);
